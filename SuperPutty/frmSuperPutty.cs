/*
 * Copyright (c) 2009 - 2015 Jim Radford http://www.jimradford.com
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions: 
 * 
 * The above copyright notice and this permission notice shall be included in
 * all copies or substantial portions of the Software.
 * 
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 * THE SOFTWARE.
 */

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using System.Diagnostics;
using System.IO;
using WeifenLuo.WinFormsUI.Docking;
using SuperPutty.Data;
using log4net;
using System.Runtime.InteropServices;
using SuperPutty.Utils;
using SuperPuTTY.Scripting;
using System.Configuration;
using System.Linq;
using SuperPutty.Gui;
using SuperPutty.Gui.Docking;
using SuperPutty.Scp;
using log4net.Core;
using System.Text.RegularExpressions;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SuperPutty
{
    public partial class frmSuperPutty : Form
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(frmSuperPutty));

        private static string XmlEditor = ConfigurationManager.AppSettings["SuperPuTTY.XmlEditor"];

        internal DockPanel DockPanel { get; private set; }

        internal readonly SessionDockingHistory SessionDocking = new SessionDockingHistory();

        private SingletonToolWindowHelper<SessionTreeview> sessions;
        private SingletonToolWindowHelper<LayoutsList> layouts;
        private SingletonToolWindowHelper<Log4netLogViewer> logViewer;
        private SingletonToolWindowHelper<SessionDetail> sessionDetail;

        private TextBoxFocusHelper tbFocusHelperHost;
        private TextBoxFocusHelper tbFocusHelperUserName;
        private TextBoxFocusHelper tbFocusHelperPassword;
        private frmDocumentSelector sendCommandsDocumentSelector;

        private NativeHookRegistration keyboardHook;
        //private NativeMethods.LowLevelKMProc llmp;
        private IntPtr KeyboardHookHandle { get { return this.keyboardHook?.Handle ?? IntPtr.Zero; } }
        private static IntPtr mHookID = IntPtr.Zero;
        private bool forceClose;
        private CancellationTokenSource sessionLoadCancellation;
        private readonly UpdateCheckCoordinator updateChecks = new UpdateCheckCoordinator();
        private Action<string> statusHandler;
        private FormWindowState lastNonMinimizedWindowState = FormWindowState.Normal;
        private Rectangle lastNormalDesktopBounds;
        private ChildWindowFocusHelper focusHelper;
        private readonly KeyboardHookState keyboardHookState = new KeyboardHookState();
        int commandMRUIndex = -1;

        private readonly TabSwitcher tabSwitcher;
        private readonly ViewState fullscreenViewState;

        private Dictionary<Keys, SuperPuttyAction> shortcuts = new Dictionary<Keys, SuperPuttyAction>();

        private ImageListPopup imgPopup = null;

        /// <summary>A collection containing send command history</summary>
        private SortableBindingList<HistoryEntry> tsCommandHistory = new SortableBindingList<HistoryEntry>();

        /// <summary>The main SuperPuTTY application form</summary>
        public frmSuperPutty()
        {
            // Verify Putty is set; Prompt user if necessary; exit otherwise
            dlgFindPutty.PuttyCheck();

            InitializeComponent();
            this.components.Add(updateChecks);

            // Modern DockPanelSuite themes render a close button on each
            // document tab instead of a single button at the strip's far edge.
            var theme = new OutlinedVS2015LightTheme();
            this.DockPanel.Theme = theme;

            FixDpiScalingIssues();

            // force toolbar locations...designer likes to flip them around
            this.tsConnect.Location = new System.Drawing.Point(0, 24);
            this.tsCommands.Location = new System.Drawing.Point(0, 49);

            if (this.DesignMode) return;

            // apply Light/Dark theme before any dock content is created
            ThemeManager.ApplyToDockPanel(this.DockPanel);
            ThemeManager.Apply(this);
            this.components.Add(new SuperPutty.Gui.Docking.TabCloseMouseFilter(this.DockPanel));

            // setup connection bar
            this.tbTxtBoxPassword.TextBox.PasswordChar = '*';
            this.tbComboProtocol.SelectedIndexChanged += this.tbComboProtocol_SelectedIndexChanged;
            this.tbComboSession.DropDown += (sender, args) => this.RefreshToolbarProfiles();
            this.RefreshConnectionToolbarData();

            // version in status bar
            this.toolStripStatusLabelVersion.Text = SuperPuTTY.DisplayVersion;

            // tool windows
            this.sessions = new SingletonToolWindowHelper<SessionTreeview>("Sessions", this.DockPanel, null, x => new SessionTreeview(x.DockPanel));
            this.layouts = new SingletonToolWindowHelper<LayoutsList>("Layouts", this.DockPanel);
            this.logViewer = new SingletonToolWindowHelper<Log4netLogViewer>("Log Viewer", this.DockPanel, null, null, this.showLogViewerToolStripMenuItem);
            this.sessionDetail = new SingletonToolWindowHelper<SessionDetail>("Session Detail", this.DockPanel, this.sessions,
                                                                              x => {
                                                                                  return new SessionDetail(x.InitializerResource as SingletonToolWindowHelper<SessionTreeview>);
                                                                              });

            // for toolbar
            this.tbFocusHelperHost = new TextBoxFocusHelper(this.tbTxtBoxHost.TextBox);
            this.tbFocusHelperUserName = new TextBoxFocusHelper(this.tbTxtBoxLogin.TextBox);
            this.tbFocusHelperPassword = new TextBoxFocusHelper(this.tbTxtBoxPassword.TextBox);
            this.sendCommandsDocumentSelector = new frmDocumentSelector(this.DockPanel) {Owner = this};

            // Send Command toolbar history
            PropertyDescriptor pd = TypeDescriptor.GetProperties(typeof(HistoryEntry))["TimeStamp"];
            ((IBindingList)tsCommandHistory).ApplySort(pd, ListSortDirection.Descending);

            tsSendCommandCombo.ComboBox.DisplayMember = "Command";
            tsSendCommandCombo.ComboBox.ValueMember = "Command";            
            tsSendCommandCombo.ComboBox.DataSource = tsCommandHistory;

            // load saved history
            if(SuperPuTTY.Settings.PersistCommandBarHistory)
                tsCommandHistory.DeserializeXML(SuperPuTTY.Settings.CommandBarHistory);

            tsSendCommandCombo.SelectedIndex = -1;

            tsCommandHistory.ListChanged += TsCommandHistory_ListChanged;
           
            // Hook into status
            statusHandler = msg => this.toolStripStatusLabelMessage.Text = msg;
            SuperPuTTY.StatusEvent += statusHandler;
            SuperPuTTY.ReportStatus("Ready");


            // Check for updates if enabled. (disabled if compiled with DEBUG)
            if (SuperPuTTY.Settings.AutoUpdateCheck)
            {
#if DEBUG
                Log.Info("Automatic Update Check Disabled in DEBUG mode");
#else
                Log.Info("Checking for updates");
                this.Shown += delegate { this.checkForUpdatesToolStripMenuItem_Click(this, EventArgs.Empty); };
#endif
            }
            // Hook into LayoutChanging/Changed
            SuperPuTTY.LayoutChanging += new EventHandler<LayoutChangedEventArgs>(SuperPuTTY_LayoutChanging);

            // Low-Level Mouse and Keyboard hooks
            NativeMethods.LowLevelKMProc keyboardCallback = KBHookCallback;
            this.keyboardHook = new NativeHookRegistration(keyboardCallback,
                () => SetKBHook(keyboardCallback), NativeMethods.UnhookWindowsHookEx, "the keyboard hook");
            // Components are disposed even when an unshown form is disposed without
            // FormClosed. The registration retains failed removals for owner retry.
            this.components.Add(this.keyboardHook);
            //llmp = MHookCallback;
            //mHookID = SetMHook(llmp);

            this.focusHelper = new ChildWindowFocusHelper(this);
            this.focusHelper.Start();
            DockPanel.ActiveContentChanged += DockPanel_ActiveContentChanged;

            // Restore window location and size
            if (SuperPuTTY.Settings.RestoreWindowLocation)
            {
                FormUtils.RestoreFormPositionAndState(this, SuperPuTTY.Settings.WindowPosition, SuperPuTTY.Settings.WindowState);
            }

            this.ResizeEnd += new EventHandler(frmSuperPutty_ResizeEnd);

            // tab switching
            this.tabSwitcher = new TabSwitcher(this.DockPanel);

            // full screen
            this.fullscreenViewState = new ViewState(this);

            // Apply Settings
            this.ApplySettings();
            this.ApplySettingsToToolbars();

            this.DockPanel.ContentAdded += DockPanel_ContentAdded;
            this.DockPanel.ContentRemoved += DockPanel_ContentRemoved;

            this.tsCommands.ImageList = SuperPuTTY.ImagesWithStop;
            this.toolStripButtonChooseIconGroup.ImageKey = "stop";
        }

        private void FixDpiScalingIssues()
        {
            this.tbComboProtocol.Size = DpiUtils.ScaleSize(this.tbComboProtocol.Size);
            this.tbComboProtocol.DropDownWidth = DpiUtils.ScaleWidth(this.tbComboProtocol.DropDownWidth);
            this.tbTxtBoxHost.Size = DpiUtils.ScaleSize(this.tbTxtBoxHost.Size);
            this.tbTxtBoxLogin.Size = DpiUtils.ScaleSize(this.tbTxtBoxLogin.Size);
            this.tbTxtBoxPassword.Size = DpiUtils.ScaleSize(this.tbTxtBoxPassword.Size);
            this.tbComboSession.Size = DpiUtils.ScaleSize(this.tbComboSession.Size);

            this.tsSendCommandCombo.Size = DpiUtils.ScaleSize(this.tsSendCommandCombo.Size);
            this.tsSendCommandCombo.DropDownWidth = DpiUtils.ScaleWidth(this.tsSendCommandCombo.DropDownWidth);
        }

        private void TsCommandHistory_ListChanged(object sender, ListChangedEventArgs e)
        {
            DateTime daysAgo = DateTime.UtcNow.Subtract(TimeSpan.FromDays(SuperPuTTY.Settings.SaveCommandHistoryDays));
            if (e.ListChangedType == ListChangedType.ItemAdded)
            {
                // purge duplicates from history
                HistoryEntry he = tsCommandHistory[e.NewIndex];
                for(int i = 0; i < tsCommandHistory.Count; i++)
                {
                    if(i != e.NewIndex 
                        && tsCommandHistory[i].Command.Equals(he.Command))
                    {
                        tsCommandHistory.RemoveAt(i);
                    }                    
                }
                
                for(int i = 0; i < tsCommandHistory.Count; i++)
                {
                    // purge old entries from history
                    if (tsCommandHistory[i].TimeStamp < daysAgo)
                    {
                        tsCommandHistory.RemoveAt(i);
                    }
                }           
            }
        }       

        void DockPanel_ContentAdded(object sender, DockContentEventArgs e)
        {
            ctlPuttyPanel p = e.Content as ctlPuttyPanel;
            if (p != null)
            {
                p.TextChanged += puttyPanel_TextChanged;
            }
        }

        void DockPanel_ContentRemoved(object sender, DockContentEventArgs e)
        {
            ctlPuttyPanel p = e.Content as ctlPuttyPanel;
            if (p != null)
            {
                p.TextChanged -= puttyPanel_TextChanged;
            }
        }

        void puttyPanel_TextChanged(object sender, EventArgs e)
        {
            ctlPuttyPanel p = (ctlPuttyPanel)sender;
            if (p == this.DockPanel.ActiveDocument)
            {
                UpdateWindowText(p.Text);
            }
        }

        void UpdateWindowText(string text)
        {
            this.Text = string.Format("{0} - {1}", SuperPuTTY.DisplayName, text);
        }

        private void frmSuperPutty_Load(object sender, EventArgs e)
        {
            ShowSettingsRecoveryNotification();
            importSettingsToolStripMenuItem.Enabled = SuperPuTTY.IsSessionCatalogReady;
            if (!SuperPuTTY.IsSessionCatalogReady)
                MessageBox.Show(this, "Saved sessions could not be loaded. Check the session file and use Reload Sessions before saving or importing changes.",
                    "Unable to load sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            this.BeginInvoke(new Action(this.LoadLayout));
        }

        private void ShowSettingsRecoveryNotification()
        {
            foreach (var provider in SuperPuTTY.Settings.Providers.OfType<PortableSettingsProvider>())
            {
                var recovery = provider.RecoveryNotification;
                if (recovery == null) continue;
                string message = "Your preferences were recovered from the previous-save backup.\n\nSettings: " +
                    recovery.SettingsFilePath;
                if (recovery.PreservedFilePath != null)
                    message += "\n\nThe damaged file was preserved at:\n" + recovery.PreservedFilePath;
                MessageBox.Show(this, message, "Preferences recovered", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private async Task RunSessionLoadAsync(Func<CancellationToken, Task> operation)
        {
            if (sessionLoadCancellation != null)
            {
                SuperPuTTY.ReportStatus("A session load is already running. Use Reload Sessions to cancel it.");
                return;
            }
            var cancellation = new CancellationTokenSource();
            sessionLoadCancellation = cancellation;
            string originalText = reloadSessionsToolStripMenuItem.Text;
            reloadSessionsToolStripMenuItem.Text = "Cancel Session Load";
            SuperPuTTY.ReportStatus("Loading sessions...");
            try
            {
                await operation(cancellation.Token);
                if (!IsDisposed && !Disposing) SuperPuTTY.ReportStatus("Sessions loaded.");
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing) SuperPuTTY.ReportStatus("Session loading canceled.");
            }
            catch (Exception ex)
            {
                Log.Warn("Unable to load sessions", ex);
                if (!IsDisposed && !Disposing && !IsShuttingDown)
                    MessageBox.Show(this, ex.Message, "Unable to load sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                sessionLoadCancellation = null;
                cancellation.Dispose();
                if (!IsDisposed && !Disposing)
                {
                    reloadSessionsToolStripMenuItem.Text = originalText;
                    importSettingsToolStripMenuItem.Enabled = SuperPuTTY.IsSessionCatalogReady;
                }
            }
        }
        
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            updateChecks.OnClosing(false);
            sessionLoadCancellation?.Cancel();
            SuperPuTTY.StatusEvent -= statusHandler;
            // free hooks
            ReleaseKeyboardHook();
            //NativeMethods.UnhookWindowsHookEx(mHookID);

            if (ShouldSaveWorkspaceOnClose) SaveWorkspaceOnClose(e.CloseReason);
            DockPanel.ActiveContentChanged -= DockPanel_ActiveContentChanged;
            this.focusHelper.Dispose();
            if (workspaceRecoveryPath != null)
                MessageBox.Show(this, "Workspace restored. Reopen SuperPuTTY to use it.\n\nRecovery archive:\n" + workspaceRecoveryPath,
                    "Workspace Restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
            base.OnFormClosed(e);
        }

        private void SaveWorkspaceOnClose(CloseReason reason)
        {
            // save window size and location if not maximized or minimized
            if (SuperPuTTY.Settings.RestoreWindowLocation)// && this.WindowState != FormWindowState.Minimized)
            {
                SuperPuTTY.Settings.WindowPosition = this.lastNormalDesktopBounds;
                SuperPuTTY.Settings.WindowState = this.WindowState == FormWindowState.Minimized ? this.WindowState = this.lastNonMinimizedWindowState : this.WindowState;
            }

            // Persist docking geometry for the next run. Session documents are
            // deliberately ignored when this automatic layout is loaded.
            if (SuperPuTTY.Settings.DefaultLayoutName == LayoutData.AutoRestore &&
                reason != CloseReason.TaskManagerClosing &&
                reason != CloseReason.WindowsShutDown)
            {
                try
                {
                    SaveLayout(SuperPuTTY.AutoRestoreLayoutPath, "Saving automatic window layout");
                }
                catch (Exception ex)
                {
                    Log.Error("Could not save the automatic window layout while closing", ex);
                }
            }

            if(SuperPuTTY.Settings.PersistCommandBarHistory)
            {
                SuperPuTTY.Settings.CommandBarHistory = tsCommandHistory.SerializeXML();
            }

            if (SuperPuTTY.Settings.RestoreWindowLocation || SuperPuTTY.Settings.PersistCommandBarHistory)
            {
                try { SuperPuTTY.Settings.Save(); }
                catch (System.Configuration.ConfigurationErrorsException ex)
                {
                    Log.Warn("Preferences were not saved while closing; the existing file was kept.", ex);
                    if (reason != CloseReason.WindowsShutDown && reason != CloseReason.TaskManagerClosing)
                        MessageBox.Show(ex.Message, "Preferences Not Saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            SessionDocking.Save();
        }

        void frmSuperPutty_ResizeEnd(object sender, EventArgs e)
        {
            SaveLastWindowBounds();
        }

        internal bool IsShuttingDown { get; private set; }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (workspaceRestoreTask != null && workspaceRecoveryPath == null)
            {
                e.Cancel = true;
                return;
            }
            if (workspaceRecoveryPath == null && SuperPuTTY.IsSessionWriteInProgress)
            {
                e.Cancel = true;
                SuperPuTTY.ReportStatus("Wait for the session save to finish before closing SuperPuTTY.");
                return;
            }
            SingleInstanceHelper.PauseReceiving();
            try
            {
                // The first close request ran the handlers before the restore started.
                if (workspaceRecoveryPath == null) base.OnFormClosing(e);
                // All confirmation and FormClosing handlers have had a chance to cancel.
                if (!e.Cancel && pendingWorkspaceRestore != null && workspaceRecoveryPath == null)
                {
                    e.Cancel = true;
                    workspaceRestoreTask = RestoreWorkspaceAndCloseAsync(pendingWorkspaceRestore);
                }
                IsShuttingDown = !e.Cancel;
                updateChecks.OnClosing(e.Cancel);
                if (IsShuttingDown)
                {
                    sessionLoadCancellation?.Cancel();
                    if (ShouldSaveWorkspaceOnClose)
                        foreach (var document in DockPanel.Contents.OfType<ToolWindowDocument>())
                            RememberSessionDocking(document);
                }
            }
            finally
            {
                if (!e.Cancel) SingleInstanceHelper.StopReceiving();
                else if (workspaceRestoreTask == null) SingleInstanceHelper.ResumeReceiving();
            }
        }

        internal void RememberSessionDocking(ToolWindowDocument document)
        {
            if (document.SavedSession == null || String.IsNullOrWhiteSpace(document.SessionWorkspace))
                return;
            if (SettingsFolderResolver.PathsEqual(document.SessionWorkspace, SuperPuTTY.Settings.SettingsFolder) &&
                document.GetCurrentSavedSession() == null)
                return;
            SessionDocking.Remember(document.SessionWorkspace, document.SavedSession.SessionId, document.LastDockPosition,
                document.SavedSession.LastDockstate);
        }

        private void frmSuperPutty_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (SuperPuTTY.Settings.ExitConfirmation && !forceClose && pendingWorkspaceRestore == null)
            {
                if (MessageBox.Show("Exit SuperPuTTY Community Edition?", "Confirm Exit", MessageBoxButtons.OKCancel, MessageBoxIcon.Exclamation) == DialogResult.Cancel)
                {
                    e.Cancel = true;
                }
            }
        }

        /// <summary>
        /// Handles focusing on tabs/windows which host PuTTY
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void dockPanel1_ActiveDocumentChanged(object sender, EventArgs e)
        {            
            FocusActiveDocument("ActiveDocumentChanged");
        }

        private void DockPanel_ActiveContentChanged(object sender, EventArgs e)
        {
            (DockPanel.ActiveContent as ctlPuttyPanel)?.SetFocusToChildApplication("ActiveContentChanged");
        }

        public void FocusActiveDocument(string caller)
        {
            if (this.DockPanel.ActiveDocument == null)
            {
                this.Text = SuperPuTTY.DisplayName;
            }
            else
            {
                ToolWindowDocument window = this.DockPanel.ActiveDocument as ToolWindowDocument;
                if (window != null)
                {
                    this.tabSwitcher.CurrentDocument = window;

                    if (window is ctlPuttyPanel panel) this.UpdateWindowText(panel.Text);
                }
            }
            (DockPanel.ActiveContent as ctlPuttyPanel)?.SetFocusToChildApplication(caller);
        }

        private void frmSuperPutty_Activated(object sender, EventArgs e)
        {
            Log.DebugFormat("[{0}] Activated", this.Handle);
            keyboardHookState.Synchronize(IsAsyncKeyDown);
            //dockPanel1_ActiveDocumentChanged(null, null);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            long modifierStateVersion = keyboardHookState.Version;
            base.OnDeactivate(e);

            if (IsHandleCreated && !IsDisposed && !Disposing)
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && !Disposing &&
                        modifierStateVersion == keyboardHookState.Version &&
                        !IsForegroundWindow(true))
                    {
                        keyboardHookState.Reset();
                    }
                }));
            }
        }

        public void SetActiveDocument(ToolWindow toolWindow)
        {
            if (this.DockPanel.ActiveDocument != toolWindow)
            {
                toolWindow.Show();
            }
        }

        #region File

        private void fileToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
        {
            backUpWorkspaceToolStripMenuItem.Enabled = WorkspaceFileOperationAvailable && SuperPuTTY.IsSessionCatalogReady;
            restoreWorkspaceToolStripMenuItem.Enabled = WorkspaceFileOperationAvailable;
            SessionData activeSession = GetDocumentSession(this.DockPanel.ActiveDocument as ToolWindowDocument);
            this.saveCurrentSessionToolStripMenuItem.Enabled =
                SuperPuTTY.IsSessionCatalogReady && activeSession != null && String.IsNullOrEmpty(activeSession.ConsoleCommand);
        }

        private async void saveCurrentSessionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ToolWindowDocument activeDocument = this.DockPanel.ActiveDocument as ToolWindowDocument;
            SessionData activeSession = GetDocumentSession(activeDocument);
            if (activeDocument == null || activeSession == null || !String.IsNullOrEmpty(activeSession.ConsoleCommand))
                return;

            SessionData savedSession = activeDocument.GetCurrentSavedSession();
            bool isSavedSession = savedSession != null;
            SessionData target = savedSession ?? activeSession.CreateSnapshot();
            SessionData editedSession = target.CreateSnapshot();
            if (!isSavedSession && activeDocument is PscpBrowserPanel)
                editedSession.Proto = ConnectionProtocol.SCP;

            // Quick-connect and command-line sessions use technical IDs such as
            // ConnectBar/host. Save new entries at the root of the session tree.
            if (!isSavedSession)
                editedSession.SessionId = editedSession.SessionName;

            using (dlgEditSession form = new dlgEditSession(editedSession, SuperPuTTY.Images))
            {
                form.Text = isSavedSession
                    ? "Update Current Session"
                    : "Save Current Session";
                form.SessionNameValidator += delegate(string name, out string error)
                {
                    string candidateId;
                    if (!TryBuildCurrentSessionId(editedSession.SessionId, name, out candidateId, out error))
                        return false;

                    if (SuperPuTTY.SessionPathConflicts(candidateId, savedSession))
                    {
                        error = "A session or folder with that path already exists";
                        return false;
                    }
                    return true;
                };

                if (form.ShowDialog(this) != DialogResult.OK)
                    return;
            }

            try
            {
                if (isSavedSession && !Object.ReferenceEquals(activeDocument.GetCurrentSavedSession(), savedSession))
                    throw new InvalidOperationException("The session catalog changed while the editor was open.");
                await SuperPuTTY.SaveSessionChangesAsync(target, editedSession);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Warn("Could not save the current session; its changes were rolled back.", ex);
                MessageBox.Show(this, "The session could not be saved.\n\n" + ex.Message,
                    "Could Not Save Session", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (activeDocument.IsDisposed || activeDocument.Disposing) return;
            activeDocument.AssociateSavedSession(target);
            activeDocument.Text = target.SessionName;
            activeDocument.TabText = target.SessionName;
            ctlPuttyPanel activeTerminal = activeDocument as ctlPuttyPanel;
            if (activeTerminal != null)
            {
                activeTerminal.TextOverride = target.SessionName;
                if (activeTerminal.AppPanel != null)
                    activeTerminal.AppPanel.Name = target.SessionId;
            }
            SuperPuTTY.ReportStatus("Saved current session: {0}", target.SessionId);
        }

        private static SessionData GetDocumentSession(ToolWindowDocument document)
        {
            ctlPuttyPanel terminal = document as ctlPuttyPanel;
            if (terminal != null)
                return terminal.Session;

            PscpBrowserPanel fileBrowser = document as PscpBrowserPanel;
            return fileBrowser == null ? null : fileBrowser.Session;
        }

        internal static bool TryBuildCurrentSessionId(
            string currentSessionId,
            string sessionName,
            out string sessionId,
            out string error)
        {
            sessionId = null;
            error = String.Empty;
            string trimmedName = sessionName == null ? String.Empty : sessionName.Trim();
            if (trimmedName.Length == 0)
            {
                error = "Empty name";
            }
            else if (trimmedName.Contains(SessionTreeview.SessionIdDelim))
            {
                error = "Invalid character ( " + SessionTreeview.SessionIdDelim + " ) in name";
            }
            else
            {
                sessionId = SessionData.CombineSessionIds(
                    SessionData.GetSessionParentId(currentSessionId),
                    trimmedName);
            }
            return error.Length == 0;
        }

        private async void toolStripMenuItem1_Click(object sender, EventArgs e)
        {
            using (var saveDialog = new SaveFileDialog
            {
                Filter = "XML Files|*.xml|All files|*.*",
                FileName = "Sessions.XML",
                InitialDirectory = Application.StartupPath
            })
            {
                if (saveDialog.ShowDialog(this) != DialogResult.OK) return;
                try { await SuperPuTTY.ExportSessionsAsync(saveDialog.FileName); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                    ex is InvalidDataException || ex is InvalidOperationException || ex is ArgumentException ||
                    ex is System.Security.SecurityException)
                {
                    Log.Warn("Could not export sessions", ex);
                    if (!IsDisposed && !Disposing)
                        MessageBox.Show(this, ex.Message, "Unable to Export Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private async void fromFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openDialog = new OpenFileDialog
            {
                Filter = "XML Files|*.xml|All files|*.*",
                FileName = "Sessions.XML",
                CheckFileExists = true,
                InitialDirectory = Application.StartupPath
            };
            if (openDialog.ShowDialog(this) == DialogResult.OK)
            {
                await RunSessionLoadAsync(token => SuperPuTTY.ImportSessionsFromFileAsync(openDialog.FileName, token));
            }
        }

        private async void fromCsvFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openDialog = new OpenFileDialog
            {
                Filter = "CSV Files|*.csv|All files|*.*",
                FileName = "Sessions.example.csv",
                CheckFileExists = true,
                InitialDirectory = Application.StartupPath
            };
            if (openDialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            try
            {
                SessionCsvImportResult result = SessionCsvImporter.Load(openDialog.FileName);
                if (!result.IsValid)
                {
                    ShowCsvImportErrors(result.Errors);
                    return;
                }

                await SuperPuTTY.ImportSessionsAsync(result.Sessions, "Imported");
                MessageBox.Show(
                    this,
                    String.Format("Successfully imported {0} session{1} into the Imported folder.",
                        result.Sessions.Count,
                        result.Sessions.Count == 1 ? String.Empty : "s"),
                    "CSV Session Import",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "The CSV file could not be imported. No sessions were added.\r\n\r\n" + ex.Message,
                    "CSV Session Import",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void ShowCsvImportErrors(IList<string> errors)
        {
            using (Form dialog = new Form())
            using (TextBox errorText = new TextBox())
            using (Button closeButton = new Button())
            {
                dialog.Text = "CSV Session Import Errors";
                dialog.ClientSize = new Size(700, 400);
                dialog.MinimumSize = new Size(500, 300);
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.MinimizeBox = false;
                dialog.MaximizeBox = true;

                errorText.Multiline = true;
                errorText.ReadOnly = true;
                errorText.ScrollBars = ScrollBars.Both;
                errorText.WordWrap = false;
                errorText.Location = new Point(12, 12);
                errorText.Size = new Size(dialog.ClientSize.Width - 24, dialog.ClientSize.Height - 58);
                errorText.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
                errorText.Text = "No sessions were imported. Correct the following errors and try again:\r\n\r\n" +
                    String.Join("\r\n", errors);

                closeButton.Text = "Close";
                closeButton.DialogResult = DialogResult.OK;
                closeButton.Size = new Size(75, 23);
                closeButton.Location = new Point(dialog.ClientSize.Width - 87, dialog.ClientSize.Height - 35);
                closeButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

                dialog.AcceptButton = closeButton;
                dialog.CancelButton = closeButton;
                dialog.Controls.Add(errorText);
                dialog.Controls.Add(closeButton);
                dialog.ShowDialog(this);
            }
        }


        private void fromPuTTYCMExportToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openDialog = new OpenFileDialog
            {
                Filter = "XML Files|*.xml|All files|*.*",
                FileName = "export.xml",
                CheckFileExists = true,
                InitialDirectory = Application.StartupPath
            };
            if (openDialog.ShowDialog(this) == DialogResult.OK)
            {
                try { SuperPuTTY.ImportSessionsFromPuttyCM(openDialog.FileName); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException)
                {
                    Log.Warn("Unable to import PuTTYCM sessions", ex);
                    MessageBox.Show(this, "Unable to import PuTTYCM sessions: " + ex.Message,
                        "Import Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }


        private void fromPuTTYSettingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            DialogResult res = MessageBox.Show(
                "Do you want to copy all sessions from PuTTY/KiTTY?  Duplicates may be created.",
                "SuperPuTTY",
                MessageBoxButtons.YesNo);
            if (res == DialogResult.Yes)
            {
                SuperPuTTY.ImportSessionsFromPuTTY();
            }
        }

        private void fromPuTTYPortableSettingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            FolderBrowserDialog openDialog = new FolderBrowserDialog
            {
                Description = "Select the portable 'Sessions' folder location",
                ShowNewFolderButton = false,
                RootFolder = Environment.SpecialFolder.MyComputer
            };
            if (openDialog.ShowDialog(this) == DialogResult.OK)
            {
                try { SuperPuTTY.ImportSessionsFromFolder(openDialog.SelectedPath); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    Log.Warn("Unable to import portable PuTTY sessions", ex);
                    MessageBox.Show(this, "Unable to import portable PuTTY sessions: " + ex.Message,
                        "Import Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void fromWinRDPRegToolStripMenuItem_Click(object sender, EventArgs e)
        {
            DialogResult res = MessageBox.Show(
                "Do you want to copy all RDP sessions from registry cache?  Duplicates may be created.",
                "SuperPuTTY",
                MessageBoxButtons.YesNo);
            if (res == DialogResult.Yes)
            {
                SuperPuTTY.ImportRDPSessionsFromWinReg();
            }
        }

        private void openSessionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            QuickSelector q = new QuickSelector();
            QuickSelectorData data = new QuickSelectorData
            {
                CaseSensitive = SuperPuTTY.Settings.QuickSelectorCaseSensitiveSearch
            };

            foreach (SessionData sd in SuperPuTTY.Sessions)
            {
                data.ItemData.AddItemDataRow(
                    sd.SessionName,
                    sd.SessionId,
                    sd.Proto == ConnectionProtocol.Cygterm || sd.Proto == ConnectionProtocol.Mintty ? Color.Blue : Color.Black,
                    null);
            }

            QuickSelectorOptions opt = new QuickSelectorOptions
            {
                Sort = data.ItemData.DetailColumn.ColumnName,
                BaseText = "Open Session"
            };

            QuickSelector d = new QuickSelector();
            if (d.ShowDialog(this, data, opt) == DialogResult.OK)
            {
                SuperPuTTY.OpenProtoSession(d.SelectedItem.Detail);
            }
        }

        private void switchSessionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (QuickSelectorData data = BuildSwitchSessionData(this.tabSwitcher.Documents))
            using (QuickSelector dialog = new QuickSelector())
            {
                QuickSelectorOptions options = new QuickSelectorOptions
                {
                    Sort = data.ItemData.DetailColumn.ColumnName,
                    BaseText = "Switch Session",
                    ShowNameColumn = true
                };
                if (dialog.ShowDialog(this, data, options) == DialogResult.OK)
                {
                    ToolWindowDocument document = dialog.SelectedItem.Tag as ToolWindowDocument;
                    if (document != null && !document.IsDisposed && !document.Disposing) document.Activate();
                }
            }
        }

        internal static QuickSelectorData BuildSwitchSessionData(IEnumerable<IDockContent> documents)
        {
            var data = new QuickSelectorData { CaseSensitive = SuperPuTTY.Settings.QuickSelectorCaseSensitiveSearch };
            foreach (ToolWindowDocument document in documents.OfType<ToolWindowDocument>())
            {
                if (document.IsDisposed || document.Disposing) continue;
                SessionData session = GetDocumentSession(document);
                if (session == null) continue;
                data.ItemData.AddItemDataRow(document.Text, session.SessionId,
                    session.Proto == ConnectionProtocol.Cygterm || session.Proto == ConnectionProtocol.Mintty ? Color.Blue : Color.Black,
                    document);
            }
            return data;
        }

        private void editSessionsInNotepadToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Process.Start(XmlEditor ?? "notepad", Path.Combine(SuperPuTTY.Settings.SettingsFolder, "Sessions.XML"));
        }

        private async void reloadSessionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (sessionLoadCancellation != null) { sessionLoadCancellation.Cancel(); return; }
            await RunSessionLoadAsync(async token =>
            {
                bool? discard = await SuperPuTTY.ResolvePendingSessionMovesAsync(this);
                if (!discard.HasValue) throw new OperationCanceledException();
                await SuperPuTTY.LoadSessionsAsync(token, discardPendingMoves: discard.Value);
            });
        }

        internal void PauseDelayedSessionSave() { sessions?.Instance?.PauseDelayedSessionSave(); }

        private void toolStripMenuItem2_Click(object sender, EventArgs e)
        {
            this.Close();
        }
        #endregion

        #region View Menu

        private void toggleCheckedState(object sender, EventArgs e)
        {
            // toggle
            ToolStripMenuItem mi = (ToolStripMenuItem)sender;
            mi.Checked = !mi.Checked;

            // save
            SuperPuTTY.Settings.ShowStatusBar = this.showStatusBarToolStripMenuItem.Checked;
            SuperPuTTY.Settings.ShowToolBarConnections = this.quickConnectionToolStripMenuItem.Checked;
            SuperPuTTY.Settings.ShowToolBarCommands = this.sendCommandsToolStripMenuItem.Checked;
            SuperPuTTY.Settings.AlwaysOnTop = this.alwaysOnTopToolStripMenuItem.Checked;
            SuperPuTTY.Settings.ShowMenuBar = this.showMenuBarToolStripMenuItem.Checked;
            SuperPuTTY.Settings.ShowLogViewerTool = this.showLogViewerToolStripMenuItem.Checked;

            SuperPuTTY.Settings.Save();

            // apply
            ApplySettingsToToolbars();
        }

        void ApplySettingsToToolbars()
        {
            this.statusStrip1.Visible = SuperPuTTY.Settings.ShowStatusBar;
            this.showStatusBarToolStripMenuItem.Checked = SuperPuTTY.Settings.ShowStatusBar;

            this.tsConnect.Visible = SuperPuTTY.Settings.ShowToolBarConnections;
            this.quickConnectionToolStripMenuItem.Checked = SuperPuTTY.Settings.ShowToolBarConnections;

            this.tsCommands.Visible = SuperPuTTY.Settings.ShowToolBarCommands;
            this.sendCommandsToolStripMenuItem.Checked = SuperPuTTY.Settings.ShowToolBarCommands;

            this.TopMost = SuperPuTTY.Settings.AlwaysOnTop;
            this.alwaysOnTopToolStripMenuItem.Checked = SuperPuTTY.Settings.AlwaysOnTop;

            this.menuStrip1.Visible = SuperPuTTY.Settings.ShowMenuBar;
            this.showMenuBarToolStripMenuItem.Checked = SuperPuTTY.Settings.ShowMenuBar;

            if (SuperPuTTY.Settings.ShowLogViewerTool)
                this.ShowLogViewer();
            else
                this.logViewer.Hide();
            this.showLogViewerToolStripMenuItem.Checked = SuperPuTTY.Settings.ShowLogViewerTool;
        }

        private void sessionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (DeferOwnLayoutOpen(() => sessionsToolStripMenuItem_Click(sender, e))) return;
            if (this.layouts.IsVisibleAsToolWindow || this.sessionDetail.IsVisibleAsToolWindow)
            {
                DockPane Pane = layouts.IsVisibleAsToolWindow ? layouts.Instance.DockHandler.Pane : sessionDetail.Instance.DockHandler.Pane;
                this.sessions.ShowWindow(Pane, DockAlignment.Top, 0.5);
            }
            else
            {
                this.sessions.ShowWindow(DockState.DockRight);
            }
        }

        private void ShowLogViewer()
        {
            if (DeferOwnLayoutOpen(ShowLogViewer)) return;
            this.logViewer.ShowWindow(DockState.DockBottom);
        }


        private void layoutsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (DeferOwnLayoutOpen(() => layoutsToolStripMenuItem_Click(sender, e))) return;
            if (this.sessionDetail.IsVisibleAsToolWindow)
            {
                this.layouts.ShowWindow(this.sessionDetail.Instance.Pane, this.sessionDetail.Instance);
            }
            else if (this.sessions.IsVisibleAsToolWindow)
            {
                this.layouts.ShowWindow(sessions.Instance.DockHandler.Pane, DockAlignment.Bottom, 0.5);
            }
            else
            {
                this.layouts.ShowWindow(DockState.DockRight);
            }
        }

        private void sessionDetailMenuItem_Click(object sender, EventArgs e)
        {
            if (DeferOwnLayoutOpen(() => sessionDetailMenuItem_Click(sender, e))) return;
            if (this.layouts.IsVisibleAsToolWindow)
            {
                this.sessionDetail.ShowWindow(this.layouts.Instance.Pane, this.layouts.Instance);
            }
            else if (this.sessions.IsVisibleAsToolWindow)
            {
                this.sessionDetail.ShowWindow(sessions.Instance.DockHandler.Pane, DockAlignment.Bottom, 0.5);
            }
            else
            {
                this.sessionDetail.ShowWindow(DockState.DockRight);
            }
        }


        private void fullScreenToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ToggleFullScreen();
        }

        void ToggleFullScreen()
        {
            if (this.fullScreenToolStripMenuItem.Checked)
            {
                Log.InfoFormat("Restore from Fullscreen");
                this.fullscreenViewState.Restore();
            }
            else
            {
                Log.InfoFormat("Go to Fullscreen");
                this.fullscreenViewState.SaveState();
                this.fullscreenViewState.Hide();
            }
            this.fullScreenToolStripMenuItem.Checked = !this.fullScreenToolStripMenuItem.Checked;

        }

        internal sealed class ToolbarPositions
        {
            private readonly ToolStrip connection;
            private readonly ToolStrip commands;
            private Point connectionLocation;
            private Point commandLocation;

            internal ToolbarPositions(ToolStrip connection, ToolStrip commands)
            {
                this.connection = connection;
                this.commands = commands;
            }

            internal void Capture()
            {
                connectionLocation = connection.Location;
                commandLocation = commands.Location;
            }

            internal void Restore()
            {
                connection.Location = connectionLocation;
                commands.Location = commandLocation;
            }
        }

        class ViewState
        {
            private readonly ToolbarPositions toolbarPositions;

            public ViewState(frmSuperPutty mainForm)
            {
                this.MainForm = mainForm;
                this.toolbarPositions = new ToolbarPositions(mainForm.tsConnect, mainForm.tsCommands);
            }

            public frmSuperPutty MainForm { get; set; }
            public bool StatusBar { get; set; }
            public bool MenuBar { get; set; }
            public bool ConnectionBar { get; set; }
            public bool CommandBar { get; set; }
            public bool SessionsWindow { get; set; }
            public bool LogWindow { get; set; }
            public bool LayoutWindow { get; set; }
            public bool SessionDetail { get; set; }

            public FormBorderStyle FormBorderStyle { get; set; }
            public FormWindowState FormWindowState { get; set; }

            public bool IsFullScreen { get; set; }

            public void SaveState()
            {
                this.toolbarPositions.Capture();
                this.StatusBar = this.MainForm.showStatusBarToolStripMenuItem.Checked;
                this.MenuBar = this.MainForm.showMenuBarToolStripMenuItem.Checked;

                this.ConnectionBar = this.MainForm.quickConnectionToolStripMenuItem.Checked;
                this.CommandBar = this.MainForm.sendCommandsToolStripMenuItem.Checked;

                this.LogWindow = this.MainForm.showLogViewerToolStripMenuItem.Checked;

                this.SessionsWindow = this.MainForm.sessions.IsVisible;
                this.LayoutWindow = this.MainForm.layouts.IsVisible;
                this.SessionDetail = this.MainForm.sessionDetail.IsVisible;

                this.FormBorderStyle = this.MainForm.FormBorderStyle;
                this.FormWindowState = this.MainForm.WindowState;

            }

            public void Hide()
            {
                try
                {
                    this.MainForm.DockPanel.Visible = false;

                    // windows
                    this.MainForm.sessions.Hide();
                    this.MainForm.layouts.Hide();
                    this.MainForm.logViewer.Hide();
                    this.MainForm.sessionDetail.Hide();

                    // log window
                    this.MainForm.logViewer.Hide();

                    // status bar
                    this.MainForm.statusStrip1.Hide();

                    // toolbars
                    this.MainForm.tsCommands.Visible = false;
                    this.MainForm.tsConnect.Visible = false;

                    // menubar
                    this.MainForm.menuStrip1.Hide();

                    this.MainForm.FormBorderStyle = FormBorderStyle.None;
                    if (this.MainForm.WindowState == FormWindowState.Maximized)
                    {
                        // if maximized, goto normal first
                        this.MainForm.WindowState = FormWindowState.Normal;
                    }
                    this.MainForm.WindowState = FormWindowState.Maximized;
                    this.MainForm.TopMost = true;

                    this.IsFullScreen = true;
                }
                finally
                {
                    this.MainForm.DockPanel.Visible = true;
                }

            }

            public void Restore()
            {
                try
                {
                    this.MainForm.DockPanel.Visible = false;

                    // windows
                    if (this.SessionsWindow) { this.MainForm.sessions.Restore(); }
                    if (this.LayoutWindow) { this.MainForm.layouts.Restore(); }
                    if (this.SessionDetail) { this.MainForm.sessionDetail.Restore(); }

                    // log window
                    if (this.LogWindow) { this.MainForm.ShowLogViewer(); }

                    // status bar
                    if (this.StatusBar) { this.MainForm.statusStrip1.Show(); }

                    // toolbars
                    this.MainForm.tsConnect.Visible = this.ConnectionBar;
                    this.MainForm.tsCommands.Visible = this.CommandBar;
                    this.toolbarPositions.Restore();

                    // menubar
                    if (this.MenuBar) { this.MainForm.menuStrip1.Show(); }

                    this.MainForm.TopMost = false;
                    this.MainForm.WindowState = this.FormWindowState;
                    this.MainForm.FormBorderStyle = this.FormBorderStyle;
                    this.IsFullScreen = false;
                }
                finally
                {
                    this.MainForm.DockPanel.Visible = true;

                }
            }
        }

        #endregion

        #region Layout

        void LoadLayout()
        {
            String dir = SuperPuTTY.LayoutsDir;
            if (Directory.Exists(dir))
            {
                this.openFileDialogLayout.InitialDirectory = dir;
                this.saveFileDialogLayout.InitialDirectory = dir;
            }

            if (SuperPuTTY.StartingSession != null)
            {
                // coming from command line, so no don't load any layout
                //SuperPuTTY.LoadLayout(null);
                SuperPuTTY.OpenSession(SuperPuTTY.StartingSession);
            }
            else
            {
                // default layout or null for hard-coded default
                SuperPuTTY.LoadLayout(SuperPuTTY.StartingLayout);
                SuperPuTTY.ApplyDockRestrictions(this.DockPanel);
            }
        }

        void SuperPuTTY_LayoutChanging(object sender, LayoutChangedEventArgs eventArgs)
        {
            if (eventArgs.IsNewLayoutAlreadyActive)
            {
                toolStripStatusLabelLayout.Text = eventArgs.New?.Name ?? String.Empty;
                return;
            }

            if (eventArgs.New == null)
            {
                if (!TryLeaveLayout()) { eventArgs.Cancel = true; return; }
                InitDefaultLayout();
                toolStripStatusLabelLayout.Text = "";
                SuperPuTTY.ReportStatus("Initialized default layout");
                return;
            }

            bool hadContents = this.DockPanel.Contents.Count > 0;
            bool restoreSessionDocuments = ShouldRestoreSessionDocuments(eventArgs.New);
            LayoutLoadResult prepared;
            Exception failure;
            bool teardownStarted;
            bool loaded = LayoutStorage.TryApply(eventArgs.New.FilePath, ValidateDockLayout, TryLeaveLayout,
                content =>
                {
                    using (var stream = new MemoryStream(content, false))
                        this.DockPanel.LoadFromXml(stream,
                            persistString => RestoreLayoutFromPersistString(persistString, restoreSessionDocuments));
                },
                () =>
                {
                    if (!CloseLayoutContents(DockPanel))
                        throw new InvalidOperationException("A window refused to close while restoring the default workspace.");
                    InitDefaultLayout();
                }, out prepared, out failure, out teardownStarted);
            if (!loaded)
            {
                if (failure == null) { eventArgs.Cancel = true; return; }
                Log.Warn("Could not load the selected layout", failure);
                if (teardownStarted)
                {
                    eventArgs.New = null;
                    toolStripStatusLabelLayout.Text = "";
                    SuperPuTTY.ReportStatus("Layout loading failed; the default workspace was requested.");
                }
                else
                {
                    eventArgs.Cancel = true;
                    if (!hadContents) InitDefaultLayout();
                    SuperPuTTY.ReportStatus("The selected layout could not be loaded.");
                }
                string message = teardownStarted
                    ? "The selected layout could not be loaded. SuperPuTTY attempted to open the default workspace. Reconnect any session tabs that were closed."
                    : "The selected layout could not be loaded. The layout change was canceled.";
                eventArgs.CompletionNotice = () => MessageBox.Show(this, message + "\n\n" + failure.Message,
                    "Unable to load layout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            toolStripStatusLabelLayout.Text = eventArgs.New.Name;
            SuperPuTTY.ReportStatus("Loaded layout: {0}", eventArgs.New.FilePath);
            if (prepared.BackupFilePath != null)
            {
                string message = "The layout was recovered from its previous-save backup:\n" + prepared.BackupFilePath;
                if (prepared.PreservedFilePath != null) message += "\n\nThe damaged original was preserved at:\n" + prepared.PreservedFilePath;
                eventArgs.CompletionNotice = () => MessageBox.Show(this, message, "Layout recovered",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private bool TryLeaveLayout()
        {
            bool closed = TryCloseLayoutContents(DockPanel, count => MessageBox.Show(this,
                String.Format("Changing layouts will close {0} active session tab(s). Continue?", count),
                "Change Layout", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK,
                FlushSessionMovesBeforeLayoutChange);
            if (!closed) SuperPuTTY.ReportStatus("Layout change canceled.");
            return closed;
        }

        private bool FlushSessionMovesBeforeLayoutChange()
        {
            if (SuperPuTTY.IsSessionWriteInProgress)
            {
                MessageBox.Show(this, "Wait for the session save to finish and try loading the layout again.",
                    "Change Layout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (!SuperPuTTY.HasPendingSessionMoves) return true;
            try { SuperPuTTY.SaveSessions(); return true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException ||
                ex is InvalidOperationException || ex is System.Security.SecurityException)
            {
                Log.Warn("Could not save session moves before changing layouts", ex);
                MessageBox.Show(this, ex.Message, "Could Not Save Session Moves", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        internal static bool TryCloseLayoutContents(DockPanel panel, Func<int, bool> confirm, Func<bool> prepare)
        {
            var active = new HashSet<ToolWindowDocument>(panel.Contents.OfType<ToolWindowDocument>().Where(NeedsLayoutCloseConfirmation));
            if (active.Count > 0 && !confirm(active.Count)) return false;
            if (!prepare()) return false;
            return CloseLayoutContents(panel, active);
        }

        private static bool NeedsLayoutCloseConfirmation(ToolWindowDocument doc)
        {
            var terminal = doc as ctlPuttyPanel;
            return doc is PscpBrowserPanel || (terminal?.AppPanel != null &&
                terminal.AppPanel.ConnectionState != SessionConnectionState.Disconnected);
        }

        private static DockPanel closingLayoutPanel;

        internal static bool DeferLayoutOpen(DockPanel panel, Action open)
        {
            return panel != null && panel == closingLayoutPanel && SuperPuTTY.DeferOpenUntilLayoutCompletes(open);
        }

        private bool DeferOwnLayoutOpen(Action open)
        {
            return DeferLayoutOpen(DockPanel, () =>
            {
                if (!IsDisposed && !Disposing && !IsShuttingDown) open();
            });
        }

        private static bool CloseLayoutContents(DockPanel panel, HashSet<ToolWindowDocument> confirmedSessions = null)
        {
            var windows = panel.Contents.OfType<ToolWindow>().ToArray();
            bool CanClose(ToolWindow window) => !window.IsDisposed && window.DockPanel == panel && window.CloseButton &&
                (confirmedSessions == null || !(window is ToolWindowDocument session) ||
                    confirmedSessions.Contains(session) || !NeedsLayoutCloseConfirmation(session));

            if (windows.Length != panel.Contents.Count || windows.Any(window => !CanClose(window))) return false;
            foreach (var window in windows)
            {
                if (!CanClose(window) || !window.PrepareLayoutClose()) return false;
            }

            // Closing handlers can pump callbacks that add windows or start sessions.
            if (windows.Length != panel.Contents.Count || windows.Any(window => !CanClose(window))) return false;
            var previousClosingPanel = closingLayoutPanel;
            closingLayoutPanel = panel;
            try
            {
                foreach (var window in windows)
                {
                    if (window.IsDisposed || window.DockPanel != panel) continue;
                    window.CloseAfterLayoutApproval();
                    if (!window.IsDisposed && window.DockPanel == panel) return false;
                }
                if (panel.Contents.Count != 0) return false;
                foreach (FloatWindow floating in panel.FloatWindows.ToArray()) floating.Dispose();
                return true;
            }
            finally { closingLayoutPanel = previousClosingPanel; }
        }

        internal static void ValidateDockLayout(byte[] content)
        {
            ValidateDockLayout(content, null);
        }

        internal static void ValidateDockLayout(byte[] content, Action<Form> inspectFloatingWindow)
        {
            // Let DockPanelSuite validate its own complete format without opening
            // session processes or touching any live application tool windows.
            var placeholders = new List<DockContent>();
            var floatingWindows = new List<FloatWindow>();
            using (var host = new Form { ShowInTaskbar = false })
            using (var theme = new OutlinedVS2015LightTheme())
            {
                theme.Extender.FloatWindowFactory = new LayoutValidationFloatWindowFactory(floatingWindows, inspectFloatingWindow);
                using (var panel = new DockPanel { Theme = theme })
                {
                    host.Controls.Add(panel);
                    try
                    {
                        using (var stream = new MemoryStream(content, false))
                            panel.LoadFromXml(stream, persistString =>
                            {
                                var placeholder = new DockContent();
                                placeholders.Add(placeholder);
                                return placeholder;
                            });
                    }
                    finally
                    {
                        foreach (var placeholder in placeholders) placeholder.Dispose();
                        foreach (var floating in floatingWindows) floating.Dispose();
                    }
                }
            }
        }

        private sealed class LayoutValidationFloatWindow : FloatWindow
        {
            internal LayoutValidationFloatWindow(DockPanel panel, DockPane pane) : base(panel, pane) { }
            internal LayoutValidationFloatWindow(DockPanel panel, DockPane pane, Rectangle bounds) : base(panel, pane, bounds) { }
            protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        private sealed class LayoutValidationFloatWindowFactory : DockPanelExtender.IFloatWindowFactory
        {
            private readonly List<FloatWindow> windows;
            private readonly Action<Form> inspect;
            internal LayoutValidationFloatWindowFactory(List<FloatWindow> windows, Action<Form> inspect)
            {
                this.windows = windows;
                this.inspect = inspect;
            }
            private FloatWindow Track(FloatWindow window)
            {
                windows.Add(window);
                inspect?.Invoke(window);
                return window;
            }
            public FloatWindow CreateFloatWindow(DockPanel panel, DockPane pane)
            {
                return Track(new LayoutValidationFloatWindow(panel, pane));
            }
            public FloatWindow CreateFloatWindow(DockPanel panel, DockPane pane, Rectangle bounds)
            {
                return Track(new LayoutValidationFloatWindow(panel, pane, bounds));
            }
        }

        void InitDefaultLayout()
        {
            this.sessionsToolStripMenuItem_Click(this, EventArgs.Empty);
            this.layoutsToolStripMenuItem_Click(this, EventArgs.Empty);
        }

        private void saveLayoutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (SuperPuTTY.CurrentLayout != null)
            {
                String file = SuperPuTTY.CurrentLayout.FilePath;
                TrySaveLayout(file);
            }
            else
            {
                saveLayoutAsToolStripMenuItem_Click(sender, e);
            }
        }

        private void saveLayoutAsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (DialogResult.OK == this.saveFileDialogLayout.ShowDialog(this))
            {
                String file = this.saveFileDialogLayout.FileName;
                if (TrySaveLayout(file)) SuperPuTTY.AddLayout(file);
            }
        }

        private bool TrySaveLayout(string file)
        {
            try
            {
                SaveLayout(file, "Saving layout: " + file);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception ||
                ex is System.Security.SecurityException)
            {
                Log.Warn("Could not save the layout", ex);
                SuperPuTTY.ReportStatus("The layout was not saved.");
                MessageBox.Show(this, ex.Message, "Unable to Save Layout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        internal void ClearLayoutStatus()
        {
            if (IsDisposed || Disposing) return;
            toolStripStatusLabelLayout.Text = String.Empty;
            saveFileDialogLayout.FileName = String.Empty;
        }

        void SaveLayout(string file, string statusMsg)
        {
            SuperPuTTY.ReportStatus(statusMsg);
            string preserved = SuperPuTTY.SaveLayoutFile(file, path => this.DockPanel.SaveAsXml(path), ValidateDockLayout);
            if (preserved != null) SuperPuTTY.ReportStatus("Saved layout. The damaged original was preserved at {0}", preserved);
        }

        internal static bool ShouldRestoreSessionDocuments(LayoutData layout)
        {
            return layout == null || layout.Name != LayoutData.AutoRestore;
        }

        private IDockContent RestoreLayoutFromPersistString(String persistString, bool restoreSessionDocuments)
        {
            if (typeof(SessionTreeview).FullName == persistString)
            {
                // session tree
                return this.sessions.Instance ?? this.sessions.Initialize();
            }
            else if (typeof(LayoutsList).FullName == persistString)
            {
                // layouts list
                return this.layouts.Instance ?? this.layouts.Initialize();
            }
            else if (typeof(Log4netLogViewer).FullName == persistString)
            {
                return this.logViewer.Instance ?? this.logViewer.Initialize();
            }
            else if (typeof(SessionDetail).FullName == persistString)
            {
                return this.sessionDetail.Instance ?? this.sessionDetail.Initialize();
            }
            else
            {
                if (!restoreSessionDocuments &&
                    persistString.StartsWith(typeof(ctlPuttyPanel).FullName, StringComparison.Ordinal))
                {
                    Log.InfoFormat("Skipping previous session document from automatic layout: {0}", persistString);
                    return null;
                }

                // putty session
                ctlPuttyPanel puttyPanel = ctlPuttyPanel.FromPersistString(persistString);
                if (puttyPanel != null)
                {
                    return puttyPanel;
                }                
            }
            return null;
        }


        #endregion

        #region Tools

        private void puTTYConfigurationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Process p = new Process {StartInfo = {FileName = SuperPuTTY.Settings.PuttyExe}};
            p.Start();

            SuperPuTTY.ReportStatus("Lauched Putty Configuration");
        }

        internal static string GetLogFileDirectory()
        {
            return Path.GetTempPath();
        }

        private void openLogFileLocationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string logDirectory = GetLogFileDirectory();
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = CommandLineOptions.QuoteArgument(logDirectory),
                    UseShellExecute = true
                });
                SuperPuTTY.ReportStatus("Opened log file location: {0}", logDirectory);
            }
            catch (Exception ex)
            {
                Log.Error("Could not open the log file location", ex);
                MessageBox.Show(
                    this,
                    "Could not open the log file location:\n" + logDirectory,
                    "Open Log File Location",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void optionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowOptions(false);
        }

        private void guiOptionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowOptions(true);
        }

        private void ShowOptions(bool guiOnly)
        {
            SuperPuTTY.ReportStatus(guiOnly ? "Editing GUI Options" : "Editing Advanced Options");

            using (dlgFindPutty dialog = new dlgFindPutty(guiOnly))
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                if (SuperPuTTY.CurrentLayout == null)
                {
                    toolStripStatusLabelLayout.Text = String.Empty;
                    saveFileDialogLayout.FileName = String.Empty;
                    saveFileDialogLayout.InitialDirectory = SuperPuTTY.LayoutsDir;
                }
                ApplySettings();
                RefreshConnectionToolbarData();

                // the dock panel theme can only change while no panes are open, so apply it on next start
                if (ThemeManager.RequiresRestart(SuperPuTTY.Settings.Theme))
                {
                    MessageBox.Show(this, "Restart SuperPuTTY for the theme change to take effect.", "Theme Changed",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }

            SuperPuTTY.ReportStatus("Ready");
        }

        void ApplySettings()
        {
            SuperPuTTY.ApplyDockRestrictions(this.DockPanel);

            // apply tab switching strategy change
            this.tabSwitcher.TabSwitchStrategy = TabSwitcher.StrategyFromTypeName(SuperPuTTY.Settings.TabSwitcher);

            this.SaveLastWindowBounds();
            this.UpdateShortcutsFromSettings();
            this.Opacity = SuperPuTTY.Settings.Opacity;
            this.DockPanel.ShowDocumentIcon = SuperPuTTY.Settings.ShowDocumentIcons;
        }

        #endregion

        #region Help Menu
        private void aboutSuperPuttyToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AboutBox1 about = new AboutBox1();
            about.ShowDialog(this);
            about = null;
        }

        // Remove in a future cleanup. No menu item is wired to this handler.
        private void superPuttyWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Process.Start("https://github.com/greyhair-atx/superputty/");
        }

        private void helpToolStripMenuItem1_Click(object sender, EventArgs e)
        {
            if (File.Exists(Application.StartupPath + @"\superputty.chm"))
            {
                Process.Start(Application.StartupPath + @"\superputty.chm");
            }
            else
            {
                DialogResult result = MessageBox.Show("Local documentation could not be found. Would you like to view the documentation online instead?", "Documentation Not Found", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (result == DialogResult.Yes)
                {
                    Process.Start("https://github.com/greyhair-atx/superputty/blob/master/docs/manual/README.md");
                }
            }
        }

        #endregion

        #region Toolbar


        private string suggestedLocalSessionName;
        private string[] toolbarProfileNames = Array.Empty<string>();

        private void tbBtnConnect_Click(object sender, EventArgs e)
        {
            TryConnectFromToolbar();
        }

        private void toolStripButtonRunAsAdministrator_Click(object sender, EventArgs e)
        {
            if (!TryGetSelectedToolbarProtocol(out var protocol) || !ConsoleApplicationPanel.Supports(protocol)) return;

            string shellName = SessionData.GetProtocolDisplayName(protocol);
            try
            {
                using (Process process = Process.Start(PuttyStartInfo.CreateElevatedConsoleStartInfo(protocol))) { }
                SuperPuTTY.ReportStatus($"Opened {shellName} as administrator.");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
            {
                SuperPuTTY.ReportStatus("Administrator launch canceled.");
            }
            catch (Win32Exception ex)
            {
                Log.Warn($"Unable to start {shellName} as administrator.", ex);
                MessageBox.Show(this, ex.Message, $"Unable to start {shellName} as administrator",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void tbItemConnect_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == (char)Keys.Enter)
            {
                TryConnectFromToolbar();
                e.Handled = true;
            }
        }

        void TryConnectFromToolbar()
        {
            if (!TryGetSelectedToolbarProtocol(out var selectedProtocol)) return;

            bool isScp = selectedProtocol == ConnectionProtocol.SCP;
            bool isLocalConsole = ConsoleApplicationPanel.Supports(selectedProtocol);
            String hostOrName = this.tbTxtBoxHost.Text == null ? "" : this.tbTxtBoxHost.Text.Trim();

            if (isLocalConsole && String.IsNullOrEmpty(hostOrName))
            {
                this.SuggestLocalSessionName(selectedProtocol, true);
                hostOrName = this.tbTxtBoxHost.Text.Trim();
            }

            if (!String.IsNullOrEmpty(hostOrName))
            {
                SessionData session;
                if (isLocalConsole)
                {
                    session = CreateLocalToolbarSession(selectedProtocol, hostOrName);
                }
                else
                {
                    bool isVnc = selectedProtocol == ConnectionProtocol.VNC;
                    HostConnectionString connStr = new HostConnectionString(hostOrName, isVnc);
                    ConnectionProtocol protocol = isScp
                        ? ConnectionProtocol.SCP
                        : connStr.Protocol.GetValueOrDefault(selectedProtocol);
                    session = new SessionData
                    {
                        Host = connStr.Host,
                        SessionName = connStr.Host,
                        SessionId = SuperPuTTY.MakeUniqueSessionId(SessionData.CombineSessionIds("ConnectBar", connStr.Host)),
                        Proto = protocol,
                        Port = connStr.Port.GetValueOrDefault(dlgEditSession.GetDefaultPort(protocol)),
                        Username = this.tbTxtBoxLogin.Text,
                        Password = this.tbTxtBoxPassword.Text,
                        PuttySession = (string)this.tbComboSession.SelectedItem
                    };
                }

                SuperPuTTY.OpenSession(new SessionDataStartInfo { Session = session, UseScp = isScp });

                if (isLocalConsole)
                {
                    this.SuggestLocalSessionName(selectedProtocol, true);
                }
            }
        }

        private void tbComboProtocol_SelectedIndexChanged(object sender, EventArgs e)
        {
            bool isLocalConsole = this.TryGetSelectedToolbarProtocol(out var protocol) && ConsoleApplicationPanel.Supports(protocol);
            this.toolStripButtonRunAsAdministrator.Available = isLocalConsole;
            if (isLocalConsole)
            {
                this.toolStripLabel2.Text = "Name";
                this.SuggestLocalSessionName(protocol, false);
            }
            else
            {
                this.toolStripLabel2.Text = "Host";
                if (!String.IsNullOrEmpty(this.suggestedLocalSessionName) &&
                    String.Equals(this.tbTxtBoxHost.Text, this.suggestedLocalSessionName, StringComparison.Ordinal))
                {
                    this.tbTxtBoxHost.Clear();
                }
                this.suggestedLocalSessionName = null;
            }
        }

        private bool TryGetSelectedToolbarProtocol(out ConnectionProtocol protocol)
        {
            string selected = this.tbComboProtocol.SelectedItem as string;
            return Enum.TryParse(selected, out protocol);
        }

        private void SuggestLocalSessionName(ConnectionProtocol protocol, bool force)
        {
            if (!force &&
                !String.IsNullOrWhiteSpace(this.tbTxtBoxHost.Text) &&
                !String.Equals(this.tbTxtBoxHost.Text, this.suggestedLocalSessionName, StringComparison.Ordinal))
            {
                return;
            }

            IEnumerable<string> savedNames = SuperPuTTY.GetAllSessions()
                .Select(session => session.SessionName);
            IEnumerable<string> openNames = this.DockPanel.DocumentsToArray()
                .OfType<ctlPuttyPanel>()
                .Select(panel => panel.Session.SessionName);
            this.suggestedLocalSessionName = GetNextLocalToolbarName(
                protocol,
                savedNames.Concat(openNames));
            this.tbTxtBoxHost.Text = this.suggestedLocalSessionName;
            this.tbTxtBoxHost.SelectAll();
        }

        internal static string GetNextLocalToolbarName(
            ConnectionProtocol protocol,
            IEnumerable<string> existingNames)
        {
            string prefix;
            switch (protocol)
            {
                case ConnectionProtocol.WINCMD:
                    prefix = "cmd";
                    break;
                case ConnectionProtocol.PS:
                    prefix = "ps";
                    break;
                default:
                    throw new ArgumentOutOfRangeException("protocol", protocol, "A local console protocol is required.");
            }

            HashSet<string> usedNames = new HashSet<string>(
                (existingNames ?? Enumerable.Empty<string>()).Where(name => !String.IsNullOrWhiteSpace(name)),
                StringComparer.OrdinalIgnoreCase);
            for (int number = 1; number < Int32.MaxValue; number++)
            {
                string candidate = prefix + "-" + number;
                if (!usedNames.Contains(candidate))
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("Unable to allocate a local console name.");
        }

        internal static SessionData CreateLocalToolbarSession(
            ConnectionProtocol protocol,
            string sessionName)
        {
            if (!ConsoleApplicationPanel.Supports(protocol))
            {
                throw new ArgumentOutOfRangeException("protocol", protocol, "A local console protocol is required.");
            }

            string name = sessionName == null ? "" : sessionName.Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException("A console name is required.", "sessionName");
            }

            return new SessionData
            {
                Host = "",
                SessionName = name,
                SessionId = SuperPuTTY.MakeUniqueSessionId(
                    SessionData.CombineSessionIds("ConnectBar", name)),
                Proto = protocol,
                Port = 0
            };
        }

        void RefreshConnectionToolbarData()
        {
            string[] protocols = SessionData.GetVisibleProtocols(SuperPuTTY.Settings.HiddenProtocols)
                .Select(protocol => protocol.ToString()).ToArray();
            if (!this.tbComboProtocol.Items.Cast<string>().SequenceEqual(protocols))
            {
                string previousProtocol = this.tbComboProtocol.SelectedItem as string;
                this.tbComboProtocol.SelectedIndexChanged -= this.tbComboProtocol_SelectedIndexChanged;
                try
                {
                    this.tbComboProtocol.Items.Clear();
                    this.tbComboProtocol.Items.AddRange(protocols);
                    this.tbComboProtocol.SelectedItem = previousProtocol != null && this.tbComboProtocol.Items.Contains(previousProtocol)
                        ? previousProtocol : protocols[0];
                }
                finally { this.tbComboProtocol.SelectedIndexChanged += this.tbComboProtocol_SelectedIndexChanged; }
                if (previousProtocol != this.tbComboProtocol.SelectedItem as string)
                    this.tbComboProtocol_SelectedIndexChanged(this.tbComboProtocol, EventArgs.Empty);
            }

            this.RefreshToolbarProfiles();
        }

        private void RefreshToolbarProfiles()
        {
            var names = PuttyDataHelper.GetSessionNames().ToArray();
            if (this.toolbarProfileNames.SequenceEqual(names, StringComparer.Ordinal)) return;

            string selection = this.tbComboSession.SelectedItem as string;
            this.tbComboSession.BeginUpdate();
            try
            {
                this.tbComboSession.Items.Clear();
                this.tbComboSession.Items.AddRange(names);
                this.tbComboSession.SelectedItem = selection != null && this.tbComboSession.Items.Contains(selection)
                    ? selection : PuttyDataHelper.SessionEmptySettings;
                this.toolbarProfileNames = names;
            }
            finally { this.tbComboSession.EndUpdate(); }
        }

        private void toolStripButtonClearFields_Click(object sender, EventArgs e)
        {
            this.tbComboProtocol.SelectedItem = this.tbComboProtocol.Items.Contains("SSH") ? "SSH" : this.tbComboProtocol.Items[0];
            this.tbTxtBoxHost.Clear();
            this.tbTxtBoxLogin.Clear();
            this.tbTxtBoxPassword.Clear();
            this.tbComboSession.SelectedItem = PuttyDataHelper.SessionEmptySettings;
        }

        /// <summary>
        /// Show selector below toolbox
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void tsBtnSelectDocs_Click(object sender, EventArgs e)
        {
            Rectangle rect = this.tbBtnSelectDocs.Bounds;
            int top = this.tsCommands.Top + this.tsCommands.Height + 3;
            int left = rect.Left + rect.Width - this.sendCommandsDocumentSelector.Width + 3;
            this.sendCommandsDocumentSelector.StartPosition = FormStartPosition.Manual;
            this.sendCommandsDocumentSelector.Location = this.PointToScreen(new Point(left, top));
            this.sendCommandsDocumentSelector.Show();
        }

        private void tsSendCommandCombo_KeyDown(object sender, KeyEventArgs e)
        {
            if (Log.Logger.IsEnabledFor(Level.Trace))
            {
                Log.DebugFormat("Keys={0}, control={1}, shift={2}, keyData={3}", e.KeyCode, e.Control, e.Shift, e.KeyData);
            }
            if (e.KeyCode == Keys.Down)
            {
                if (tsSendCommandCombo.Items.Count > 0)
                {
                    commandMRUIndex--;
                    if (commandMRUIndex < 0)
                    {
                        commandMRUIndex = tsSendCommandCombo.Items.Count - 1;
                    }
                    if (commandMRUIndex >= 0)
                    {
                        tsSendCommandCombo.SelectedIndex = commandMRUIndex;                        
                        tsSendCommandCombo.SelectionStart = tsSendCommandCombo.Text.Length;
                    }
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                for(int i = 0; i < tsSendCommandCombo.Items.Count; i++)
                {
                    Console.WriteLine("{0} {1} MRUOld:{2}", i, ((HistoryEntry)tsSendCommandCombo.Items[i]).ToString(), commandMRUIndex);
                }

                if (tsSendCommandCombo.Items.Count > 0)
                {
                    commandMRUIndex++;
                    if (commandMRUIndex >= tsSendCommandCombo.Items.Count)
                    {
                        commandMRUIndex = 0;
                    }
                    if (commandMRUIndex < tsSendCommandCombo.Items.Count)
                    {
                        tsSendCommandCombo.SelectedIndex = commandMRUIndex;
                        tsSendCommandCombo.SelectionStart = tsSendCommandCombo.Text.Length;
                    }
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                // send commands
                TrySendCommandsFromToolbar(new CommandData(this.tsSendCommandCombo.Text, new KeyEventArgs(Keys.Enter)), !this.tbBtnMaskText.Checked);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.KeyCode != Keys.ControlKey && !e.Alt)
            {
                // special keys
                TrySendCommandsFromToolbar(new CommandData(e), !this.tbBtnMaskText.Checked);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }


        private void tbBtnSendCommand_Click(object sender, EventArgs e)
        {
            TrySendCommandsFromToolbar(new CommandData(this.tsSendCommandCombo.Text, new KeyEventArgs(Keys.Enter)), !this.tbBtnMaskText.Checked);
        }

        private void toggleCommandMaskToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.tbBtnMaskText.PerformClick();
        }

        private void tbBtnMaskText_Click(object sender, EventArgs e)
        {
            IntPtr handle = NativeMethods.GetWindow(this.tsSendCommandCombo.ComboBox.Handle, NativeMethods.GetWindowCmd.GW_CHILD);
            if (this.tbBtnMaskText.Checked)
            {
                NativeMethods.SendMessage(handle, NativeMethods.EM_SETPASSWORDCHAR, (int)'*', 0);
            }
            else
            {
                NativeMethods.SendMessage(handle, NativeMethods.EM_SETPASSWORDCHAR, 0, 0);
            }
            this.tsSendCommandCombo.ComboBox.Refresh();
        }

        // Remove in a future cleanup. Toolbar callers use the overload that takes CommandData.
        /// <summary>Send command from send command toolbar to open sessions</summary>
        /// <param name="saveHistory">If true, save the history in the command toolbar combobox</param>
        /// <returns>The number of commands sent</returns>
        private int TrySendCommandsFromToolbar(bool saveHistory)
        {
            return TrySendCommandsFromToolbar(new CommandData(this.tsSendCommandCombo.Text), saveHistory);
        }

        /// <summary>Send commands to open sessions</summary>
        /// <param name="command">The <seealso cref="CommandData"/> object containing text and or keyboard commands</param>
        /// <param name="saveHistory">If True, save the history in the command toolbar combobox</param>
        /// <returns>The number terminals commands have been sent to</returns>
        private int TrySendCommandsFromToolbar(CommandData command, bool saveHistory)
        {
            int sent = 0;

            if(this.DockPanel.Contents.Count > 0)
            {
                foreach (IDockContent doc in VisualOrderTabSwitchStrategy.GetDocuments(this.DockPanel))
                {
                    if (doc is ctlPuttyPanel)
                    {
                        ctlPuttyPanel panel = doc as ctlPuttyPanel;
                        if (this.toolStripButtonChooseIconGroup.ImageKey != "" && this.toolStripButtonChooseIconGroup.ImageKey != "stop" && (panel.Session.ImageKey == "" || panel.Session.ImageKey != this.toolStripButtonChooseIconGroup.ImageKey))
                        {
                            continue;
                        }
                        if (this.sendCommandsDocumentSelector.IsDocumentSelected(panel))
                        {
                            IntPtr handle = panel.AppPanel?.AppWindowHandle ?? IntPtr.Zero;
                            if (handle == IntPtr.Zero) continue;
                            //Log.InfoFormat("SendCommand: session={0}, command=[{1}], handle={2}", panel.Session.SessionId, command, handle);

                            try
                            {
                                command.SendToTerminal(handle);
                            }
                            catch (NotSupportedException)
                            {
                                SuperPuTTY.ReportStatus("This key combination is not supported for background terminal input.");
                                continue;
                            }
                            catch (InvalidOperationException)
                            {
                                SuperPuTTY.ReportStatus("Unable to send input: the terminal is unavailable, busy running a script, or not responding.");
                                continue;
                            }

                            sent++;                 
                        }
                    }
                }                 

                if (sent > 0)
                {
                    // success...clear text and save in mru                    
                    if (command != null && !string.IsNullOrEmpty(command.Command) && saveHistory)
                    {
                        if (this.InvokeRequired)
                        {
                            this.BeginInvoke((MethodInvoker)delegate {
                                tsCommandHistory.Insert(0, new HistoryEntry() { Command = command.Command });
                            });
                        }
                        else
                        {                            
                            tsCommandHistory.Insert(0, new HistoryEntry() { Command = command.Command });
                        }                       
                    }

                    if (this.InvokeRequired)
                    {
                        this.BeginInvoke((MethodInvoker)delegate {
                            this.tsSendCommandCombo.Text = string.Empty;
                        });
                    }
                    else
                    {
                        this.tsSendCommandCombo.Text = string.Empty;
                    }
                }
            }
            return sent;
        }

        #endregion

        #region Mouse and Keyboard Hooks

        private static IntPtr SetKBHook(NativeMethods.LowLevelKMProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                return NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, proc, NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        internal void ReleaseKeyboardHook()
        {
            this.keyboardHook?.TryRemove();
            this.keyboardHookState.Reset();
        }

        private static bool IsAsyncKeyDown(Keys keyCode)
        {
            return (NativeMethods.GetAsyncKeyState((int)keyCode) & 0x8000) != 0;
        }

        // Intercept keyboard messages for Ctrl-F4 and Ctrl-Tab handling
        private IntPtr KBHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            return NativeCallbackGuard.Keyboard(nCode, wParam, lParam,
                () => this.keyboardHook != null && this.keyboardHook.IsEnabled &&
                    Enabled && !IsDisposed && !Disposing && !IsShuttingDown,
                HandleKeyboardHook, (code, w, l) => NativeMethods.CallNextHookEx(KeyboardHookHandle, code, w, l),
                failure =>
                {
                    this.keyboardHookState.Reset();
                    Log.Error("Error handling a keyboard-hook notification", failure);
                });
        }

        private IntPtr? HandleKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                NativeMethods.KBDLLHOOKSTRUCT keyboardData =
                    (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));
                Keys keys = (Keys)keyboardData.vkCode;

                // Let input generated by SuperPuTTY pass through without treating it
                // as physical state or recursively executing SuperPuTTY shortcuts.
                if (KeyboardHookState.IsSuperPuttyInjectedInput(keyboardData))
                {
                    return null;
                }

                bool isKeyDown = wParam == (IntPtr)NativeMethods.WM_KEYDOWN || wParam == (IntPtr)NativeMethods.WM_SYSKEYDOWN;
                keyboardHookState.Update(keys, isKeyDown);

                bool isControlDown = keyboardHookState.IsControlDown;
                bool isShiftDown = keyboardHookState.IsShiftDown;
                bool isAltDown = keyboardHookState.IsAltDown;
                bool isWinDown = keyboardHookState.IsWinDown;
                Keys shortcut = keys;
                if (isControlDown) shortcut |= Keys.Control;
                if (isShiftDown) shortcut |= Keys.Shift;
                if (isAltDown) shortcut |= Keys.Alt;
                bool isShortcut = isKeyDown && !isWinDown && !keyboardHookState.IsAltGrDown &&
                    KeyboardShortcut.CanAssign(shortcut);
                bool isTabSwitchModifier = !isKeyDown &&
                    (keys == Keys.LControlKey || keys == Keys.RControlKey || keys == Keys.LShiftKey || keys == Keys.RShiftKey);
                if (!isShortcut && !isTabSwitchModifier && !(isKeyDown && isWinDown)) return null;

                if (Log.Logger.IsEnabledFor(Level.Trace))
                {
                    Log.DebugFormat("### KBHook: nCode={0}, wParam={1}, lParam={2} ({4,-4} - {3}) [{5}{6}{7}{8}]",
                        nCode, wParam, keyboardData.vkCode, keys, isKeyDown ? "Down" : "Up",
                        isControlDown ? "Ctrl" : "", isAltDown ? "Alt" : "", isShiftDown ? "Shift" : "", isWinDown ? "Win" : "");
                }

                IntPtr foregroundWindow = NativeMethods.GetForegroundWindow();
                bool embeddedWindowIsForeground = IsForegroundWindow(foregroundWindow, false);
                bool superPuttyIsForeground = embeddedWindowIsForeground || foregroundWindow == Handle;

                if (superPuttyIsForeground)
                {
                    // SuperPutty or Putty is the window in front...

                    if (isTabSwitchModifier && SuperPuTTY.Settings.EnableControlTabSwitching && !isControlDown && !isShiftDown)
                    {
                        // Update the recent-tab order after any queued Ctrl-Tab actions.
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && !IsShuttingDown) tabSwitcher.CurrentDocument = DockPanel.ActiveDocument as ToolWindow;
                        }));
                    }

                    if (isShortcut && SuperPuTTY.Settings.EnableControlTabSwitching && isControlDown && !isAltDown && keys == Keys.Tab)
                    {
                        var move = isShiftDown ? SuperPuttyAction.PrevTab : SuperPuttyAction.NextTab;
                        if (DockPanel.ActiveDocument is ToolWindowDocument && TryQueueShortcut(move)) return (IntPtr)1;
                    }

                    if (isShortcut && SuperPuTTY.Settings.EnableKeyboadShortcuts &&
                        shortcuts.TryGetValue(shortcut, out var action) && TryQueueShortcut(action)) return (IntPtr)1;
                }

                if (embeddedWindowIsForeground)
                {
                    if (isKeyDown && isWinDown && (keys & Keys.KeyCode) == Keys.Left)
                    {
                        if (isShiftDown)
                        {
                            ShiftWindow(-1);
                        }
                        else
                        {
                            if (!TrySnapWindow(Keys.Left))
                            {
                                return null;
                            }
                        }
                        return (IntPtr)1;
                    }
                    if (isKeyDown && isWinDown && (keys & Keys.KeyCode) == Keys.Right)
                    {
                        if (isShiftDown)
                        {
                            ShiftWindow(1);
                        }
                        else
                        {
                            if (!TrySnapWindow(Keys.Right))
                            {
                                return null;
                            }
                        }
                        return (IntPtr)1;
                    }
                    if (isKeyDown && isWinDown && (keys & Keys.KeyCode) == Keys.Up)
                    {
                        if (TrySnapWindow(Keys.Up))
                        {
                            return (IntPtr)1;
                        }
                    }
                    if (isKeyDown && isWinDown && (keys & Keys.KeyCode) == Keys.Down)
                    {
                        if (TrySnapWindow(Keys.Down))
                        {
                            return (IntPtr)1;
                        }
                    }
                    if (isKeyDown && isAltDown && !isControlDown && keys == Keys.F4)
                    {
                        BeginInvoke(new Action(Application.Exit));
                        return (IntPtr)1;
                    }
                }

            }

            return null;
        }

        // Remove in a future cleanup. The mouse hook registration is disabled.
        private static IntPtr SetMHook(NativeMethods.LowLevelKMProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                return NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, proc, NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        // Remove in a future cleanup along with the disabled mouse hook registration.
        private IntPtr MHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)NativeMethods.WM.LBUTTONUP || wParam == (IntPtr)NativeMethods.WM.RBUTTONUP) && IsForegroundWindow(true))
            {
                this.BringToFront();
                //if (!Menu_IsMouseOver()) dockPanel.Focus();
            }
            return NativeMethods.CallNextHookEx(mHookID, nCode, wParam, lParam);
        }

        private bool FindChildControl(Control control, IntPtr hWnd)
        {
            if (control.Handle == hWnd)
                return true;

            ctlPuttyPanel p = control as ctlPuttyPanel;
            if (p?.AppPanel?.AppWindowHandle == hWnd)
                return true;

            foreach (Control child in control.Controls)
                if (FindChildControl(child, hWnd))
                    return true;

            return false;
        }

        internal bool IsForegroundWindow(bool includeMainForm)
        {
            return IsForegroundWindow(NativeMethods.GetForegroundWindow(), includeMainForm);
        }

        private bool IsForegroundWindow(IntPtr fgWindow, bool includeMainForm)
        {
            if (includeMainForm && this.Handle == fgWindow) return true; // main form is FG

            if (FindChildControl(this.DockPanel, fgWindow))
            {
                return true;
            }
            foreach (FloatWindow fw in this.DockPanel.FloatWindows)
            {
                if (FindChildControl(fw, fgWindow))
                {
                    return true;
                }
            }
            return false;

            //foreach (Form f in Application.OpenForms) { if (f.Handle == fgWindow) return true; }
            /*List<IntPtr> result = new List<IntPtr>();
            GCHandle listHandle = GCHandle.Alloc(result);
            try
            {
                NativeMethods.EnumWindowProc childProc = new NativeMethods.EnumWindowProc(EnumWindow);
                NativeMethods.EnumChildWindows(this.Handle, childProc, GCHandle.ToIntPtr(listHandle));
            }
            finally
            {
                if (listHandle.IsAllocated)
                    listHandle.Free();
            }
            return result.Count > 0;*/
        }
        
        /*private static bool EnumWindow(IntPtr handle, IntPtr pointer)
        {
            GCHandle gch = GCHandle.FromIntPtr(pointer);
            StringBuilder sb = new StringBuilder(128);
            NativeMethods.GetWindowText(handle, sb, 127);
            Log.DebugFormat("Enumerated Window: {0} # {1}", handle, sb.ToString());
            List<IntPtr> list = gch.Target as List<IntPtr>;
            if (handle == NativeMethods.GetForegroundWindow()) list.Add(handle);
            if (list.Count == 0) return true; else return false;
        }*/

        void UpdateShortcutsFromSettings()
        {
            // Clear both the keyboard hook bindings and the WinForms menu bindings.
            this.shortcuts.Clear();
            this.fullScreenToolStripMenuItem.ShortcutKeys = Keys.None;
            this.optionsToolStripMenuItem.ShortcutKeys = Keys.None;
            this.openSessionToolStripMenuItem.ShortcutKeys = Keys.None;
            this.switchSessionToolStripMenuItem.ShortcutKeys = Keys.None;

            if (!SuperPuTTY.Settings.EnableKeyboadShortcuts) return;

            foreach (KeyboardShortcut ks in SuperPuTTY.Settings.LoadShortcuts())
            {
                try
                {
                    // shortcuts
                    SuperPuttyAction action = (SuperPuttyAction)Enum.Parse(typeof(SuperPuttyAction), ks.Name);
                    Keys keys = ks.Key | ks.Modifiers;
                    if (keys != Keys.None && !KeyboardShortcut.CanAssign(keys))
                    {
                        Log.WarnFormat("Ignoring a shortcut that could consume ordinary typing: {0}", ks);
                        keys = Keys.None;
                    }
                    if (keys != Keys.None) this.shortcuts.Add(keys, action);

                    // sync menu items
                    switch (action)
                    {
                        case SuperPuttyAction.FullScreen:
                            this.fullScreenToolStripMenuItem.ShortcutKeys = keys;
                            break;
                        case SuperPuttyAction.Options:
                            this.optionsToolStripMenuItem.ShortcutKeys = keys;
                            break;
                        case SuperPuttyAction.OpenSession:
                            this.openSessionToolStripMenuItem.ShortcutKeys = keys;
                            break;
                        case SuperPuttyAction.SwitchSession:
                            this.switchSessionToolStripMenuItem.ShortcutKeys = keys;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log.ErrorFormat("Error creating shortcut: " + ks + ", disabled.", ex);
                }

            }
        }

        private bool TryQueueShortcut(SuperPuttyAction action)
        {
            if (!CanExecuteShortcut(action)) return false;
            BeginInvoke(new Action(() =>
            {
                if (Enabled && !IsDisposed && !IsShuttingDown && IsForegroundWindow(true) && CanExecuteShortcut(action))
                    ExecuteSuperPuttyAction(action);
            }));
            return true;
        }

        private bool CanExecuteShortcut(SuperPuttyAction action)
        {
            var document = DockPanel.ActiveDocument as ToolWindow;
            var session = document as ctlPuttyPanel;
            switch (action)
            {
                case SuperPuttyAction.CloseTab: return document != null;
                case SuperPuttyAction.NextTab:
                case SuperPuttyAction.PrevTab:
                    var tabs = tabSwitcher.Documents;
                    return tabs.Count > 1 && tabs.Contains(document);
                case SuperPuttyAction.DuplicateSession:
                case SuperPuttyAction.RenameTab: return session?.Session != null;
                case SuperPuttyAction.RestartSession: return session?.CanRestartSession == true;
                case SuperPuttyAction.FocusActiveSession: return (DockPanel.ActiveContent as ctlPuttyPanel)?.AppPanel?.ExternalProcessCaptured == true;
                case SuperPuttyAction.GotoCommandBar:
                case SuperPuttyAction.GotoConnectionBar: return !fullscreenViewState.IsFullScreen;
                default: return true;
            }
        }

        bool ExecuteSuperPuttyAction(SuperPuttyAction action)
        {
            ctlPuttyPanel activePanel = this.DockPanel.ActiveDocument as ctlPuttyPanel;
            bool success = true;

            Log.InfoFormat("Executing action, name={0}", action);
            switch (action)
            {
                case SuperPuttyAction.CloseTab:
                    ToolWindow win = this.DockPanel.ActiveDocument as ToolWindow;
                    if (win != null) { win.Close(); }
                    break;
                case SuperPuttyAction.NextTab:
                    this.tabSwitcher.MoveToNextDocument();
                    break;
                case SuperPuttyAction.PrevTab:
                    this.tabSwitcher.MoveToPrevDocument();
                    break;
                case SuperPuttyAction.FullScreen:
                    this.ToggleFullScreen();
                    break;
                case SuperPuttyAction.OpenSession:
                    KeyEventWindowActivator.ActivateForm(this);
                    this.openSessionToolStripMenuItem.PerformClick();
                    break;
                case SuperPuttyAction.SwitchSession:
                    KeyEventWindowActivator.ActivateForm(this);
                    this.switchSessionToolStripMenuItem.PerformClick();
                    break;
                case SuperPuttyAction.Options:
                    KeyEventWindowActivator.ActivateForm(this);
                    this.optionsToolStripMenuItem.PerformClick();
                    break;
                case SuperPuttyAction.DuplicateSession:
                    if (activePanel != null && activePanel.Session != null)
                        SuperPuTTY.OpenProtoSession(activePanel.Session);
                    break;
                case SuperPuttyAction.RestartSession:
                    success = activePanel != null && activePanel.RestartSession();
                    break;
                case SuperPuttyAction.GotoCommandBar:
                    if (!this.fullscreenViewState.IsFullScreen)
                    {
                        KeyEventWindowActivator.ActivateForm(this);
                        if (!this.tsCommands.Visible)
                        {
                            this.toggleCheckedState(this.sendCommandsToolStripMenuItem, EventArgs.Empty);
                        }
                        this.tsSendCommandCombo.Focus();
                    }
                    break;
                case SuperPuttyAction.GotoConnectionBar:
                    // perhaps consider allowing this later...need to really have a better approach to the state saving/invoking the toggle.
                    if (!this.fullscreenViewState.IsFullScreen)
                    {
                        KeyEventWindowActivator.ActivateForm(this);
                        if (!this.tsConnect.Visible)
                        {
                            this.toggleCheckedState(this.quickConnectionToolStripMenuItem, EventArgs.Empty);
                        }
                        this.tbTxtBoxHost.Focus();
                    }
                    break;
                case SuperPuttyAction.FocusActiveSession:
                    (DockPanel.ActiveContent as ctlPuttyPanel)?.SetFocusToChildApplication("ExecuteAction");
                    break;
                case SuperPuttyAction.OpenScriptEditor:
                    KeyEventWindowActivator.ActivateForm(this);
                    toolStripButtonRunScript_Click(this, EventArgs.Empty);
                    break;
                case SuperPuttyAction.RenameTab:                    
                    if (activePanel != null && activePanel.Session != null)
                    {
                        dlgRenameItem dialog = new dlgRenameItem
                        {
                            ItemName = activePanel.Text,
                            DetailName = activePanel.Session.SessionId
                        };

                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            activePanel.Text = activePanel.TextOverride = dialog.ItemName;                            
                        }                        
                    }
                    break;
                default:
                    success = false;
                    break;
            }

            return success;
        }


        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.Alt) == Keys.Alt)
            {
                menuStrip1.Visible = true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        #endregion

        #region Tray
        private void frmSuperPutty_Resize(object sender, EventArgs e)
        {
            if (SuperPuTTY.Settings.MinimizeToTray)
            {
                if (FormWindowState.Minimized == this.WindowState && !notifyicon.Visible)
                {
                    notifyicon.Visible = true;
                    this.ShowInTaskbar = false;

                }
                else if (FormWindowState.Normal == this.WindowState || FormWindowState.Maximized == this.WindowState)
                {
                    notifyicon.Visible = false;
                    this.lastNonMinimizedWindowState = this.WindowState;
                }
            }

            SaveLastWindowBounds();
        }

        private void SaveLastWindowBounds()
        {
            if (this.WindowState == FormWindowState.Normal)
            {
                this.lastNormalDesktopBounds = this.DesktopBounds;
            }
        }

        private void notifyicon_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                this.ShowInTaskbar = true;
                this.WindowState = this.lastNonMinimizedWindowState;
            }
        }

        private void exitSuperPuTTYToolStripMenuItem_Click(object sender, EventArgs e)
        {
            forceClose = true;
            this.Close();
        }

        #endregion

        #region Diagnostics

        private void logWindowLocationsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LogWindowLocations(this.DockPanel);
        }

        internal static void LogWindowLocations(DockPanel dockPanel)
        {
            if (dockPanel == null || dockPanel.IsDisposed || dockPanel.Disposing)
                return;

            foreach (IDockContent content in dockPanel.DocumentsToArray())
            {
                Control panel = content as Control;
                if (panel == null || panel.IsDisposed || panel.Disposing || !panel.IsHandleCreated)
                    continue;

                // SCP and other managed documents have no hosted application.
                ApplicationPanel application = (content as ctlPuttyPanel)?.AppPanel;
                IntPtr window = application != null && !application.IsDisposed && !application.Disposing
                    ? application.AppWindowHandle : IntPtr.Zero;
                NativeMethods.RECT rect = new NativeMethods.RECT();
                string applicationBounds = window != IntPtr.Zero && NativeMethods.GetWindowRect(window, ref rect)
                    ? rect.ToString() : "unavailable";
                Point p = panel.PointToScreen(Point.Empty);
                Log.InfoFormat(
                    "[{0,-20} {1,8}] WindowLocations: panel={2}, app={3}, x={4}, y={5}, type={6}",
                    panel.Text + (content == dockPanel.ActiveDocument ? "*" : ""),
                    window, panel.DisplayRectangle, applicationBounds, p.X, p.Y, panel.GetType().Name);
            }
        }

        private void cleanUpStrayProcessesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                Regex regex = new Regex(@"^(putty|pscp|cthelper|bash|mintty)$", RegexOptions.IgnoreCase);
                IDictionary<string, List<Process>> procs = new Dictionary<string, List<Process>>();
                foreach (Process p in Process.GetProcesses())
                {
                    if (regex.IsMatch(p.ProcessName))
                    {
                        List<Process> procList;
                        if (!procs.TryGetValue(p.ProcessName, out procList))
                        {
                            procList = new List<Process>();
                            procs.Add(p.ProcessName, procList);
                        }
                        procList.Add(p);
                    }
                }

                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, List<Process>> plist in procs)
                {
                    sb.AppendFormat("{0} ({1})", plist.Key, plist.Value.Count).AppendLine();
                }
                if (procs.Count > 0 && DialogResult.OK == MessageBox.Show(this, sb.ToString(), "Kill Processes?", MessageBoxButtons.OKCancel))
                {
                    int success = 0;
                    int error = 0;
                    foreach (KeyValuePair<string, List<Process>> plist in procs)
                    {
                        foreach (Process procToKill in plist.Value)
                        {
                            try
                            {
                                procToKill.Kill();
                                success++;
                            }
                            catch (Exception ex)
                            {
                                Log.ErrorFormat("Error killing proc: {0} ({1})", procToKill.ProcessName, procToKill.Id, ex);
                                error++;
                            }
                        }
                    }
                    MessageBox.Show(this, string.Format("Killed {0} processes, {1} errors", success, error), "Clean Up Complete");
                }
            }
            catch (Exception ex)
            {
                string msg = "";
                Log.Error(msg, ex);
                MessageBox.Show(this, msg, "Error Cleaning Processes");
            }
        }

        private void menuStrip1_MenuDeactivate(object sender, EventArgs e)
        {
            menuStrip1.Visible = SuperPuTTY.Settings.ShowMenuBar;
        }

        /// <summary>Check for a newer version of the SuperPuTTY Application</summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void checkForUpdatesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (IsDisposed || Disposing || IsShuttingDown) return;
            Log.Info("Checking for application update");
            try
            {
                string updateChannel = SuperPuTTY.Settings.UpdateChannel;
                string releaseApiUrl = UpdateChannel.GetReleaseApiUrl(updateChannel);
                bool showCurrentVersion = Object.ReferenceEquals(sender, checkForUpdatesToolStripMenuItem);
                Log.InfoFormat("Using {0} update channel ({1})", updateChannel, releaseApiUrl);
                await updateChecks.RunAsync(token => UpdateRequestClient.DownloadJsonAsync(releaseApiUrl, token),
                    (success, content) =>
                    {
                        if (!IsDisposed && !Disposing && !IsShuttingDown && IsHandleCreated)
                            HandleUpdateResponse(success, content, showCurrentVersion);
                    });
            }
            catch (Exception ex)
            {
                Log.Warn("An exception occurred while starting the update check", ex);
            }
        }

        private void HandleUpdateResponse(bool success, string content, bool showCurrentVersion)
        {
            if (!success)
            {
                MessageBox.Show("There was an error while checking for updates. Please try again later.", "Error during update check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Log.Warn("An error occurred trying to check for program updates: " + content);
                return;
            }

            try
            {
                GitRelease latest;
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(GitRelease));
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(content)))
                    latest = (GitRelease)serializer.ReadObject(stream);

                Version latestVersion = latest.GetVersion();
                Version currentVersion = new Version(SuperPuTTY.Version);
                if (latestVersion.CompareTo(currentVersion) > 0)
                {
                    Log.Info("New application version found: " + latest.version);
                    if (MessageBox.Show(
                        "An updated version of SuperPuTTY (" + latest.version + ") is available. Would you like to visit the download page?",
                        "SuperPuTTY Update Found",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                    {
                        Uri releaseUri;
                        if (Uri.TryCreate(latest.release_url, UriKind.Absolute, out releaseUri) &&
                            String.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                        {
                            Process.Start(releaseUri.AbsoluteUri);
                        }
                        else
                        {
                            throw new InvalidDataException("The release URL was not a valid HTTPS URL.");
                        }
                    }
                }
                else if (showCurrentVersion)
                {
                    MessageBox.Show("You are running the latest version of SuperPuTTY Community Edition", "SuperPuTTY CE Update Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Unable to process the update response", ex);
                MessageBox.Show("The update service returned an invalid response.", "Error during update check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        #endregion

        protected override void WndProc(ref Message m)
        {
            bool callBase = this.focusHelper.WndProcForFocus(ref m);
            if (callBase)
            {
                base.WndProc(ref m);
            }
        }

        public enum TabTextBehavior
        {
            Static,
            Dynamic,
            Mixed
        }

        /// <summary>Open a window which will allow multiline scripts (commands) to be sent to hosts.</summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void toolStripButtonRunScript_Click(object sender, EventArgs e)
        {            
            dlgScriptEditor editor = new dlgScriptEditor();
            editor.ScriptReady += Editor_ScriptReady;
            editor.SetDesktopLocation(MousePosition.X, MousePosition.Y);                       
            editor.Show();           
        }
        
        /// <summary>Process the script.</summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Editor_ScriptReady(object sender, ExecuteScriptEventArgs e)
        {            
            if (!String.IsNullOrEmpty(e.Script))
            {
                string[] scriptlines = e.Script.Split('\n');
                if (scriptlines.Length > 0 
                    && e.IsSPSL)
                {
                    // Snapshot selection on the UI thread. Never retarget a running script.
                    var targets = new List<SPSL.ScriptTarget>();
                    foreach (IDockContent doc in VisualOrderTabSwitchStrategy.GetDocuments(this.DockPanel))
                    {
                        var panel = doc as ctlPuttyPanel;
                        if (panel?.AppPanel == null || !this.sendCommandsDocumentSelector.IsDocumentSelected(panel)) continue;
                        string icon = this.toolStripButtonChooseIconGroup.ImageKey;
                        if (icon != "" && icon != "stop" && panel.Session.ImageKey != icon) continue;
                        targets.Add(SPSL.ScriptTarget.ForPanel(panel.AppPanel));
                    }
                    e.Targets = targets.ToArray();
                    SPSL.BeginExecuteScript(e);
                }
                else // Not a spsl script
                {
                    foreach (string line in scriptlines)
                    {
                        TrySendCommandsFromToolbar(new CommandData(line.TrimEnd('\n'), new KeyEventArgs(Keys.Enter)), !this.tbBtnMaskText.Checked);
                    }
                }
            }
        }

        #region Icon

        /// <summary>Open an icon selector which allows to force sending only to connections using the same icon.</summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void toolStripButtonChooseIconGroup_Click(object sender, EventArgs e)
        {            
            if (this.imgPopup == null)
            {
                // TODO: ImageList is null on initial installation and will throw a nullreference exception when creating a new session and trying to select an image.

                int n = tsCommands.ImageList.Images.Count;
                int x = (int) Math.Floor(Math.Sqrt(n)) + 1;
                int cols = x;
                int rows = x;

                imgPopup = new ImageListPopup
                {
                    BackgroundColor = Color.FromArgb(241, 241, 241),
                    BackgroundOverColor = Color.FromArgb(102, 154, 204)
                };
                imgPopup.Init(this.tsCommands.ImageList, 8, 8, cols, rows);
                imgPopup.ItemClick += new ImageListPopupEventHandler(this.OnIconFilterClicked);
            }

            Point pt = PointToScreen(new Point(this.toolStripButtonChooseIconGroup.Bounds.Left, this.toolStripButtonChooseIconGroup.Bounds.Bottom));
            imgPopup.Show(pt.X + 2, pt.Y);       
        }

        private void OnIconFilterClicked(object sender, ImageListPopupEventArgs e)
        {
            if (imgPopup == sender)
            {
                toolStripButtonChooseIconGroup.ImageKey = e.SelectedItem;
                Log.Info("Changed icon filter to: " + this.toolStripButtonChooseIconGroup.ImageKey);
            }
        } 

        #endregion

        private bool TrySnapWindow(Keys direction)
        {
            IntPtr previousForegroundWindow = NativeMethods.GetForegroundWindow();
            if (!NativeMethods.SetForegroundWindow(this.Handle))
            {
                Log.WarnFormat("Unable to focus SuperPuTTY before snapping {0}. Win32Error={1}",
                    direction, Marshal.GetLastWin32Error());
                return false;
            }

            // The physical Windows key is still down. Forward only the arrow to
            // the main form so Windows performs the snap without changing the
            // user's physical Windows-key state.
            NativeMethods.INPUT[] inputs =
            {
                CreateKeyboardInput(direction, NativeMethods.KEYEVENTF_EXTENDEDKEY),
                CreateKeyboardInput(direction, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP)
            };

            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
            if (sent != (uint)inputs.Length)
            {
                Log.WarnFormat("Unable to send snap input for {0}. Sent {1} of {2} events. Win32Error={3}",
                    direction, sent, inputs.Length, Marshal.GetLastWin32Error());

                if (previousForegroundWindow != IntPtr.Zero && previousForegroundWindow != Handle &&
                    !NativeMethods.SetForegroundWindow(previousForegroundWindow))
                {
                    Log.WarnFormat("Unable to restore the previous foreground window after snap failure. Win32Error={0}",
                        Marshal.GetLastWin32Error());
                }
                return false;
            }

            return true;
        }

        private static NativeMethods.INPUT CreateKeyboardInput(Keys key, uint flags)
        {
            return new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                data = new NativeMethods.InputUnion
                {
                    keyboard = new NativeMethods.KEYBDINPUT
                    {
                        wVk = (ushort)key,
                        dwFlags = flags,
                        dwExtraInfo = KeyboardHookState.SuperPuttyInputMarker
                    }
                }
            };
        }

        private void ShiftWindow(int offset)
        {
            if (Screen.AllScreens.Length < 2)
                return;

            Screen currentScreen = Screen.FromControl(this);
            List<Screen> orderedScreens = new List<Screen>(Screen.AllScreens);
            orderedScreens.Sort((screen1, screen2) => (screen1.Bounds.Left < screen2.Bounds.Left) ? -1 : 1);

            int nextScreenIndex = (orderedScreens.IndexOf(currentScreen) + offset + Screen.AllScreens.Length) % Screen.AllScreens.Length;
            Screen nextScreen = orderedScreens[nextScreenIndex];

            if (this.WindowState == FormWindowState.Maximized)
            {
                NativeMethods.SetWindowPos(this.Handle, IntPtr.Zero,
                    nextScreen.Bounds.X, nextScreen.Bounds.Y, nextScreen.Bounds.Width, nextScreen.Bounds.Height,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_ASYNCWINDOWPOS | NativeMethods.SWP_FRAMECHANGED);
            }
            else
            {
                Rectangle newBounds = this.Bounds;
                newBounds.X = Left - currentScreen.Bounds.Left + nextScreen.Bounds.Left;
                newBounds.Y = Top - currentScreen.Bounds.Top + nextScreen.Bounds.Top;
                if (newBounds.Width > nextScreen.Bounds.Width)
                    newBounds.Width = nextScreen.Bounds.Width;
                if (newBounds.Height > nextScreen.Bounds.Height)
                    newBounds.Height = nextScreen.Bounds.Height;
                if (newBounds.Right > nextScreen.Bounds.Right)
                    newBounds.X = nextScreen.Bounds.Right - newBounds.Width;
                if (newBounds.Top > nextScreen.Bounds.Bottom)
                    newBounds.Y = nextScreen.Bounds.Bottom - newBounds.Height;
                this.Bounds = newBounds;
            }
        }
    }
}
