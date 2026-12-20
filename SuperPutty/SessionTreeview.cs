/*
 * Copyright (c) 2009 Jim Radford http://www.jimradford.com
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
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using log4net;
using SuperPutty.Data;
using SuperPutty.Utils;
using WeifenLuo.WinFormsUI.Docking;
using SuperPutty.Gui;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;


namespace SuperPutty
{
    public delegate void SelectionChangedHandler(SessionData Session);

    public partial class SessionTreeview : ToolWindow, IComparer
    {
        public event SelectionChangedHandler SelectionChanged;
        private static readonly ILog Log = LogManager.GetLogger(typeof(SessionTreeview));

        // Legacy configuration name: this prompts before a large Connect All
        // operation; it never caps the number of sessions or open tabs.
        private static readonly int ConnectAllConfirmationThreshold = Convert.ToInt32(ConfigurationManager.AppSettings["SuperPuTTY.MaxSessionsToOpen"] ?? "10");
        internal const int ConnectAllParallelStartups = 3;
        private static readonly TimeSpan ConnectAllLaunchInterval = TimeSpan.FromMilliseconds(150);
        private CancellationTokenSource connectAllCancellation;

        public const string SessionIdDelim = "/";
        public const string ImageKeySession = "computer";
        public const string ImageKeyFolder = "folder";
        private const int RootLabelMaxLength = 260; // Windows tree-view display limit.

        private DockPanel m_DockPanel;
        private bool isRenamingNode;
        private bool rebuildingTree;
        private string sessionSaveError;
        private readonly System.Windows.Forms.Timer searchTimer;
        private readonly ErrorProvider searchError;
        private string searchMode;
        private string searchQuery = String.Empty;
        private bool foldersFirst;
        private bool showingSearchResults;
        TreeNode nodeRoot;
        ImageList imgIcons = new ImageList();
        Func<SessionData, bool> filter;
        private readonly HashSet<SessionData> subscribedSessions = new HashSet<SessionData>();

        private static string RootLabel
        {
            get
            {
                string label = SuperPuTTY.Settings.SessionsTreeRootLabel?.Trim();
                if (String.IsNullOrEmpty(label)) return "/root";
                if (label.Length <= RootLabelMaxLength) return label;

                // A label saved by an earlier build may cross the limit within a Unicode character.
                int length = RootLabelMaxLength;
                if (Char.IsHighSurrogate(label[length - 1])) length--;
                return label.Substring(0, length);
            }
        }

        public SessionData SelectedSession
        {
            get
            {
                if (treeView1.SelectedNode != null && treeView1.SelectedNode.Tag is SessionData)
                {
                    return treeView1.SelectedNode.Tag as SessionData;
                }
                return null;
            }
        }

        /// <summary>
        /// Instantiate the treeview containing the sessions
        /// </summary>
        /// <param name="dockPanel">The DockPanel container</param>
        /// <remarks>Having the dockpanel container is necessary to allow us to
        /// dock any terminal or file transfer sessions from within the treeview class</remarks>
        public SessionTreeview(DockPanel dockPanel)
        {
            m_DockPanel = dockPanel;
            this.Font = new System.Drawing.Font("Microsoft Sans Serif", 7.8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
            InitializeComponent();
            this.searchTimer = new System.Windows.Forms.Timer(this.components) { Interval = 200 };
            this.searchError = new ErrorProvider(this.components) { ContainerControl = this, BlinkStyle = ErrorBlinkStyle.NeverBlink };
            this.searchError.SetIconPadding(this.txtSearch, -18);
            this.searchTimer.Tick += this.searchTimer_Tick;
            this.txtSearch.TextChanged += this.txtSearch_TextChanged;
            this.treeView1.HideSelection = false;
            if (SuperPuTTY.Images != null)
            {
                this.treeView1.ImageList = SuperPuTTY.Images;
            }
            this.ApplySettings();

            // populate sessions in the treeview from the registry
            this.LoadSessions();
            this.ExpandInitialTree();
            SuperPuTTY.Sessions.ListChanged += new ListChangedEventHandler(Sessions_ListChanged);
            SuperPuTTY.Settings.SettingsApplied += Settings_SettingsApplied;
        }

        void ExpandInitialTree()
        {
            if (SuperPuTTY.Settings.ExpandSessionsTreeOnStartup)
            {
                ExpandPopulatedFolders(nodeRoot);
                this.treeView1.SelectedNode = nodeRoot;
            }
            else
            {
                // start with semi-collapsed view
                nodeRoot.Expand();
                foreach (TreeNode node in this.nodeRoot.Nodes)
                {
                    if (!IsSessionNode(node))
                    {
                        node.Collapse();
                    }
                }
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
        }

        void Settings_SettingsApplied(object sender, EventArgs e)
        {
            this.ApplySettings();
        }

        void ApplySettings()
        {
            string mode = SuperPuTTY.Settings.SessionsSearchMode;
            bool modeChanged = mode != searchMode;
            bool sortChanged = foldersFirst != SuperPuTTY.Settings.SessiontreeShowFoldersFirst;
            searchMode = mode;
            foldersFirst = SuperPuTTY.Settings.SessiontreeShowFoldersFirst;
            this.treeView1.ShowLines = SuperPuTTY.Settings.SessionsTreeShowLines;
            this.treeView1.Font = SuperPuTTY.Settings.SessionsTreeFont;
            this.panelSearch.Visible = SuperPuTTY.Settings.SessionsShowSearch;

            if (nodeRoot == null) return;
            string rootLabel = RootLabel;
            if (nodeRoot.Text != rootLabel) nodeRoot.Text = rootLabel;
            bool liveSearchPending = searchTimer.Enabled && SuperPuTTY.Settings.FilterSessionsOnChange;
            if (modeChanged && (liveSearchPending || searchQuery.Length > 0) &&
                ApplySearch(liveSearchPending ? txtSearch.Text : searchQuery, sortChanged)) return;
            if (sortChanged) LoadSessions(preserveEmptyFolders: true);
        }

        protected override void OnClosed(EventArgs e)
        {
            ReleaseSessionSubscriptions();
            base.OnClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel && !LayoutCloseApproved && !FlushPendingSessionSave())
            {
                e.Cancel = true;
                MessageBox.Show(this, "The moved sessions could not be saved.\n\n" + sessionSaveError,
                    "Could Not Save Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SubscribeSession(SessionData session)
        {
            if (!subscribedSessions.Add(session)) return;
            session.OnPropertyChanged += SessionPropertyChanged;
            session.OnPropertyChanging += SessionPropertyChanging;
        }

        private void DetachSessionEvents()
        {
            foreach (var session in subscribedSessions)
            {
                session.OnPropertyChanged -= SessionPropertyChanged;
                session.OnPropertyChanging -= SessionPropertyChanging;
            }
            subscribedSessions.Clear();
        }

        private void ReleaseSessionSubscriptions()
        {
            DetachSessionEvents();
            SuperPuTTY.Sessions.ListChanged -= Sessions_ListChanged;
            SuperPuTTY.Settings.SettingsApplied -= Settings_SettingsApplied;
        }

        void LoadSessions(bool preserveEmptyFolders = false, Func<SessionData, bool> match = null)
        {
            string selectedId = SelectedSession == null
                ? treeView1.SelectedNode == null ? null : GetNodePath(treeView1.SelectedNode)
                : SelectedSession.SessionId;
            var expandedPaths = GetExpandedPaths(nodeRoot).ToList();
            var emptyFolders = preserveEmptyFolders ? GetEmptyFolderPaths(nodeRoot).ToList() : null;
            var sessions = SuperPuTTY.GetAllSessions();
            var builder = new SessionTreeBuilder();
            rebuildingTree = true;
            treeView1.BeginUpdate();
            try
            {
                DetachSessionEvents();
                treeView1.Nodes.Clear();
                nodeRoot = new TreeNode(RootLabel)
                {
                    Name = "root", ImageKey = ImageKeyFolder, SelectedImageKey = ImageKeyFolder,
                    ContextMenuStrip = contextMenuStripFolder
                };
                foreach (SessionData session in sessions) TryAddSessionNode(session, match, builder);
                if (emptyFolders?.Count > 0) RestoreEmptyFolders(emptyFolders, sessions, builder);
                builder.AttachChildren(CompareNodes);
                treeView1.Nodes.Add(nodeRoot);
                RestoreExpandedPaths(expandedPaths, builder);
                if (selectedId != null) treeView1.SelectedNode = FindNode(selectedId, builder);
            }
            finally
            {
                treeView1.EndUpdate();
                rebuildingTree = false;
            }
            SelectionChanged?.Invoke(SelectedSession);
        }

        private void TryAddSessionNode(SessionData session, Func<SessionData, bool> match = null, SessionTreeBuilder builder = null)
        {
            SubscribeSession(session);
            TreeNode nodeParent = this.nodeRoot;
            var isMatch = match ?? this.filter;
            if (isMatch == null || isMatch(session))
            {
                if (session.SessionId != null && session.SessionId != session.SessionName)
                {
                    // take session id and create folder nodes
                    nodeParent = FindOrCreateParentNode(session.SessionId, builder);
                }
                AddSessionNode(nodeParent, session, builder);
            }
        }

        public void SessionPropertyChanged(SessionData Session, String PropertyName)
        {
            if (Session == null || IsDisposed || Disposing || SuperPuTTY.IsUpdatingSessionCatalog)
                return;

            if (PropertyName == "SessionName" || PropertyName == "ImageKey")
            {
                TreeNode Node = FindSessionNode(Session.SessionId);
                if (Node == null)
                {
                    // It is possible that the session id was changed before the
                    // session name. In this case, we check to see if we
                    // can find a node with the old session id that is also associated
                    // to the session data.
                    Node = FindSessionNode(Session.OldSessionId);
                    if (Node == null || Node.Tag != Session)
                        return;
                }

                bool nameChanged = Node.Text != Session.SessionName;
                Node.Text = Session.SessionName;
                Node.Name = Session.SessionName;
                Node.ImageKey = Session.ImageKey;
                Node.SelectedImageKey = Session.ImageKey;

                if (nameChanged)
                {
                    bool wasSelected = treeView1.SelectedNode == Node;
                    var parent = Node.Parent;
                    Node.Remove();
                    InsertSortedNode(parent, Node);
                    if (wasSelected) treeView1.SelectedNode = Node;
                }
            }
            else if (PropertyName == "SessionId" && !SuperPuTTY.IsUpdatingSessionCatalog)
            {
                TreeNode Node = FindSessionNode(Session.OldSessionId);
                if (Node == null)
                {
                    // It is possible that the session name was changed before the
                    // session id. In this case, we check to see if we
                    // can find a node with the current session id that is also associated
                    // to the session data.
                    Node = FindSessionNode(Session.SessionId);
                    if (Node == null || Node.Tag != Session)
                        return;
                }

                try
                {
                    this.isRenamingNode = true;
                    SuperPuTTY.RemoveSession(Session.OldSessionId);
                    SuperPuTTY.AddSession(Session);
                }
                finally
                {
                    this.isRenamingNode = false;
                }
            }
        }

        public void SessionPropertyChanging(SessionData Session, String AttributeName, Object NewValue, ref bool CancelChange)
        {
            if (Session == null || IsDisposed || Disposing || SuperPuTTY.IsUpdatingSessionCatalog)
                return;

            if (AttributeName == "SessionName")
            {
                TreeNode Node = FindSessionNode(Session.SessionId);
                if (Node == null)
                    return;

                String Error = "";
                bool IsValid = ValidateSessionNameChange(Node.Parent, Node, NewValue as String, out Error);
                if (!IsValid)
                {
                    CancelChange = true;
                    MessageBox.Show(Error);
                }
            }
        }

        void Sessions_ListChanged(object sender, ListChangedEventArgs e)
        {
            if (isRenamingNode)
            {
                return;
            }
            BindingList<SessionData> sessions = (BindingList<SessionData>) sender;
            if (e.ListChangedType == ListChangedType.ItemAdded)
            {
                SessionData session = sessions[e.NewIndex];
                TryAddSessionNode(session);
            }
            else if (e.ListChangedType == ListChangedType.Reset || e.ListChangedType == ListChangedType.ItemDeleted)
            {
                LoadSessions(e is SuperPuTTY.SessionSaveResetEventArgs);
            }
        }

        private void treeView1_AfterSelect(object sender, TreeViewEventArgs e)
        {
            if (!rebuildingTree && this.SelectionChanged != null)
            {
                this.SelectionChanged(this.SelectedSession);
            }
        }

        /// <summary>
        /// Opens the selected session when the node is double clicked in the treeview
        /// </summary>
        /// <param name="sender">The treeview control that was double clicked</param>
        /// <param name="e">An Empty EventArgs object</param>
        private void treeView1_NodeMouseDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            // e is null if this method is called from connectToolStripMenuItem_Click
            TreeNode node = e != null ? e.Node : treeView1.SelectedNode;

            if (IsSessionNode(node) && node == treeView1.SelectedNode)
            {
                SessionData sessionData = (SessionData)node.Tag;
                SuperPuTTY.OpenSession(new SessionDataStartInfo { Session = sessionData });
            }
        }


        /// <summary>
        /// Create/Update a session entry
        /// </summary>
        /// <param name="sender">The toolstripmenuitem control that was clicked</param>
        /// <param name="e">An Empty EventArgs object</param>
        private async void CreateOrEditSessionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SessionData session = null;
            TreeNode node = null;
            TreeNode nodeRef = this.nodeRoot;
            string title = null;
            if (sender is ToolStripMenuItem)
            {
                ToolStripMenuItem menuItem = (ToolStripMenuItem)sender;
                bool isFolderNode = IsFolderNode(treeView1.SelectedNode);
                if (menuItem.Text.ToLower().Equals("new") || isFolderNode)
                {
                    session = new SessionData();
                    nodeRef = isFolderNode ? treeView1.SelectedNode : treeView1.SelectedNode.Parent;
                    title = "Create New Session";
                }
                else if (menuItem == this.createLikeToolStripMenuItem)
                {
                    // copy as
                    session = (SessionData) ((SessionData) treeView1.SelectedNode.Tag).Clone();
                    session.SessionId = SuperPuTTY.MakeUniqueSessionId(session.SessionId);
                    session.SessionName = SessionData.GetSessionNameFromId(session.SessionId);
                    nodeRef = treeView1.SelectedNode.Parent;
                    title = "Create New Session Like " + session.OldName;
                }
                else
                {
                    // edit, session node selected
                    // We make a clone of the session since we do not want to directly edit the real object.
                    session = (SessionData)((SessionData)treeView1.SelectedNode.Tag).Clone();
                    node = treeView1.SelectedNode;
                    nodeRef = node.Parent;
                    title = "Edit Session: " + session.SessionName;
                }
            }

            dlgEditSession form = new dlgEditSession(session, this.treeView1.ImageList) {Text = title};
            form.SessionNameValidator += delegate(string txt, out string error)
            {
                bool IsValid = ValidateSessionNameChange(nodeRef, node, txt, out error);
                return IsValid;
            };
            
            if (form.ShowDialog(this) == DialogResult.OK)
            {
                SessionData savedSession = node == null ? session : (SessionData)node.Tag;
                // A new session's parent is selected in the tree, rather than in the editor.
                if (node == null && nodeRoot != nodeRef)
                {
                    UpdateSessionId(nodeRef, session);
                    session.SessionId = SessionData.CombineSessionIds(session.SessionId, session.SessionName);
                }

                try
                {
                    await SuperPuTTY.SaveSessionChangesAsync(savedSession, session);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                    ex is System.IO.IOException || ex is System.IO.InvalidDataException || ex is UnauthorizedAccessException)
                {
                    Log.Warn("Could not save the edited session; its changes were rolled back.", ex);
                    if (!IsDisposed && !Disposing) MessageBox.Show(this, "The session could not be saved.\n\n" + ex.Message,
                        "Could Not Save Session", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Saving rebuilds the tree; select the replacement node by its final ID.
                if (!IsDisposed && !Disposing) this.treeView1.SelectedNode = FindSessionNode(savedSession.SessionId);
            }
            
        }

        private void RestoreEmptyFolders(IEnumerable<string> paths, IEnumerable<SessionData> sessions, SessionTreeBuilder builder)
        {
            // Saved session paths take precedence over folders that only exist in the tree.
            var savedPaths = new HashSet<string>(sessions.Select(session => session.SessionId), StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                TreeNode parent = nodeRoot;
                string prefix = String.Empty;
                foreach (string part in path.Split('/'))
                {
                    prefix = prefix.Length == 0 ? part : prefix + "/" + part;
                    if (savedPaths.Contains(prefix)) break;
                    parent = FindChildNode(parent, part, builder) ?? AddFolderNode(parent, part, builder);
                }
            }
        }

        private bool ValidateSessionNameChange(TreeNode ParentNode, TreeNode Node, String NewName, out String Error)
        {
            if (String.IsNullOrWhiteSpace(NewName))
            {
                Error = "Empty name";
                return false;
            }
            bool IsEdit = Node != null;
            Error = String.Empty;
            bool IsDupeNode;
            if (IsEdit)
                IsDupeNode = ParentNode.Nodes.ContainsKey(NewName) && ParentNode.Nodes[NewName] != Node;
            else
                IsDupeNode = ParentNode.Nodes.ContainsKey(NewName);

            string path = CombineNodePath(ParentNode, NewName);
            var session = Node == null ? null : Node.Tag as SessionData;
            bool sameSession = session != null && String.Equals(session.SessionId, path, StringComparison.OrdinalIgnoreCase);
            if (IsDupeNode || (!sameSession && SuperPuTTY.SessionPathExists(path)))
            {
                Error = "Session with same name exists";
            }
            else if (NewName.Contains(SessionIdDelim))
            {
                Error = "Invalid character ( " + SessionIdDelim + " ) in name";
            }
            return string.IsNullOrEmpty(Error);
        }

        /// <summary>
        /// Forces a node to be selected when right clicked, this assures the context menu will be operating
        /// on the proper session entry.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void treeView1_NodeMouseClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                treeView1.SelectedNode = treeView1.GetNodeAt(e.X, e.Y);
            }          
        }

        /// <summary>
        /// Delete a session entry from the treeview and the registry
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void deleteToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var session = treeView1.SelectedNode?.Tag as SessionData;
            if (session == null) return;
            if (MessageBox.Show("Are you sure you want to delete " + session.SessionName + "?", "Delete Session?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                await TryDeleteSessionsAsync(new[] { session });
            }
        }

        /// <summary>
        /// Open a directory listing on the selected nodes host to allow dropping files
        /// for drag + drop copy.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void fileBrowserToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SessionData session = (SessionData)treeView1.SelectedNode.Tag;
            SuperPuTTY.OpenScpSession(session);
        }

        /// <summary>
        /// Shortcut for double clicking an entries node.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void connectToolStripMenuItem_Click(object sender, EventArgs e)
        {
            treeView1_NodeMouseDoubleClick(null, null);
        }

        /// <summary>
        /// Open putty with args but as external process
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void connectExternalToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = this.treeView1.SelectedNode;
            if (IsSessionNode(node))
            {
                SessionData sessionData = (SessionData)node.Tag;
                PuttyStartInfo startInfo = new PuttyStartInfo(sessionData);
                startInfo.StartStandalone();
            }
        }

        private void pingToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!WCMDStartInfo.CanPing(this.SelectedSession))
                return;

            SessionData session = WCMDStartInfo.CreatePingSession(this.SelectedSession,
                sender == this.pingContinuouslyToolStripMenuItem);
            if (sender == this.pingExternallyToolStripMenuItem)
                new PuttyStartInfo(session).StartStandalone();
            else
                SuperPuTTY.OpenSession(new SessionDataStartInfo { Session = session });
        }

        private void connectInNewSuperPuTTYToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = this.treeView1.SelectedNode;
            if (IsSessionNode(node))
            {
                SuperPuTTY.LoadSessionInNewInstance(((SessionData)node.Tag).SessionId);
            }
        }

        private void newFolderToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = this.treeView1.SelectedNode;
            if (node != null)
            {
                dlgRenameItem dialog = new dlgRenameItem
                {
                    Text = "New Folder",
                    ItemName = "New Folder",
                    DetailName = "",
                    ItemNameValidator = delegate(string txt, out string error)
                    {
                        error = String.Empty;
                        if (node.Nodes.ContainsKey(txt) || SuperPuTTY.SessionPathExists(CombineNodePath(node, txt)))
                        {
                            error = "Node with same name exists";
                        }
                        else if (txt.Contains(SessionIdDelim))
                        {
                            error = "Invalid character ( " + SessionIdDelim + " ) in name";
                        }
                        else if (string.IsNullOrEmpty(txt) || txt.Trim() == String.Empty)
                        {
                            error = "Empty folder name";
                        }

                        return string.IsNullOrEmpty(error);
                    }
                };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    AddFolderNode(node, dialog.ItemName);
                }
            }
        }

        private async void renameToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = this.treeView1.SelectedNode;
            if (node != null)
            {
                if (node == nodeRoot)
                {
                    PromptRenameRoot();
                    return;
                }
                dlgRenameItem dialog = new dlgRenameItem
                {
                    Text = "Rename Folder",
                    ItemName = node.Text,
                    DetailName = "",
                    ItemNameValidator = delegate(string txt, out string error)
                    {
                        error = String.Empty;
                        if (String.IsNullOrWhiteSpace(txt))
                            error = "Empty folder name";
                        else if ((node.Parent.Nodes.ContainsKey(txt) && !String.Equals(txt, node.Text, StringComparison.OrdinalIgnoreCase)) ||
                            (!String.Equals(txt, node.Text, StringComparison.OrdinalIgnoreCase) && SuperPuTTY.SessionPathExists(CombineNodePath(node.Parent, txt))))
                        {
                            error = "Node with same name exists";
                        }
                        else if (txt.Contains(SessionIdDelim))
                        {
                            error = "Invalid character ( " + SessionIdDelim + " ) in name";
                        }
                        return string.IsNullOrEmpty(error);
                    }
                };
                if (dialog.ShowDialog(this) == DialogResult.OK && node.Text != dialog.ItemName)
                {
                    try
                    {
                        RenameFolderNode(node, dialog.ItemName);
                        if (SuperPuTTY.HasPendingSessionMoves) await SuperPuTTY.SaveSessionsAsync();
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                        ex is System.IO.IOException || ex is System.IO.InvalidDataException || ex is UnauthorizedAccessException)
                    {
                        MessageBox.Show(this, ex.Message, "Rename Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
        }

        private void PromptRenameRoot()
        {
            using (var dialog = new dlgRenameItem
            {
                Text = "Rename Root",
                DetailName = "Root label",
                ItemNameMaxLength = RootLabelMaxLength,
                ItemName = nodeRoot.Text,
                ItemNameValidator = (string text, out string error) =>
                {
                    error = RootLabelValidationError(text.Trim());
                    return error == null;
                }
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { RenameRoot(dialog.ItemName, SuperPuTTY.Settings.Save); }
                catch (Exception ex) when (ex is ConfigurationErrorsException || ex is InvalidOperationException || ex is ArgumentException)
                {
                    MessageBox.Show(this, ex.Message, "Rename Root", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        internal void RenameRoot(string label, Action persistSettings)
        {
            label = label?.Trim();
            string error = RootLabelValidationError(label);
            if (error != null) throw new ArgumentException(error, nameof(label));

            var settings = SuperPuTTY.Settings;
            string previous = settings.SessionsTreeRootLabel;
            if (label == previous) return;
            settings.SessionsTreeRootLabel = label;
            try { persistSettings(); }
            catch
            {
                settings.SessionsTreeRootLabel = previous;
                throw;
            }
            nodeRoot.Text = label;
        }

        private static string RootLabelValidationError(string label)
        {
            if (String.IsNullOrEmpty(label)) return "Enter a root label.";
            if (label.Length > RootLabelMaxLength) return $"Enter a root label of {RootLabelMaxLength} characters or fewer.";
            return null;
        }

        private async void removeFolderToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = treeView1.SelectedNode;
            if (node == null || node == nodeRoot) return;
            string folder = GetNodePath(node);
            var sessions = SuperPuTTY.GetSessionsInFolder(folder);
            if (sessions.Count == 0) { node.Remove(); return; }
            if (MessageBox.Show("Remove Folder [" + node.Text + "] and [" + sessions.Count + "] sessions?",
                "Remove Folder?", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (await TryDeleteSessionsAsync(sessions) && !IsDisposed && !Disposing)
            {
                // ResetAfterSave retains empty folders for edits; an explicitly deleted folder is removed here.
                FindNode(folder)?.Remove();
                SuperPuTTY.ReportStatus("Removed Folder, {0} and {1} sessions", folder, sessions.Count);
            }
        }

        private async Task<bool> TryDeleteSessionsAsync(IEnumerable<SessionData> sessions)
        {
            try
            {
                await SuperPuTTY.DeleteSessionsAsync(sessions);
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException ||
                ex is System.IO.InvalidDataException || ex is InvalidOperationException || ex is System.Security.SecurityException)
            {
                Log.Warn("Unable to delete saved sessions", ex);
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, "Unable to Delete Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private async void connectAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (connectAllCancellation != null)
            {
                connectAllCancellation.Cancel();
                SuperPuTTY.ReportStatus("Pending Connect All launches canceled. Tabs already launched will stay open.");
                return;
            }

            TreeNode node = this.treeView1.SelectedNode;
            if (node == null || IsSessionNode(node)) return;
            var sessions = new List<SessionData>();
            GetAllSessions(node, sessions);
            if (sessions.Count == 0) return;

            string targets = showingSearchResults ? "visible sessions" : "sessions";
            int available = SuperPuTTY.AvailableSessionTabs(m_DockPanel);
            if (sessions.Count > available)
            {
                MessageBox.Show(this, $"This folder contains {sessions.Count} {targets} and there are {available} available tab slots. Select a smaller folder or close some tabs.",
                    ConnectAllLabel, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (sessions.Count > ConnectAllConfirmationThreshold &&
                MessageBox.Show(this, $"Open {sessions.Count} {targets} in this folder?", ConnectAllLabel,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;

            using (var cancellation = new CancellationTokenSource())
            {
                connectAllCancellation = cancellation;
                connectAllToolStripMenuItem.Text = "Cancel Connect All";
                SuperPuTTY.ReportStatus("Starting {0} {1}. To stop pending launches, choose Cancel Connect All from the folder menu.", sessions.Count, targets);
                try
                {
                    var result = await RunConnectAllAsync(sessions, session => SuperPuTTY.OpenBatchSessionAsync(session, cancellation.Token),
                        ConnectAllLaunchInterval, cancellation.Token);
                    if (IsDisposed || Disposing || (SuperPuTTY.MainForm?.IsShuttingDown ?? false)) return;

                    string summary = $"Connect All finished. {result.Opened} started, {result.Failures.Length} failed, {result.Canceled} canceled.";
                    if (result.WaitingForSignIn > 0) summary += $" {result.WaitingForSignIn} waiting for RDP sign-in.";
                    if (result.Starting > 0) summary += $" {result.Starting} still starting.";
                    SuperPuTTY.ReportStatus(summary);
                    if (result.Failures.Length > 0)
                    {
                        foreach (string failure in result.Failures) Log.Warn(failure);
                        string details = String.Join(Environment.NewLine, result.Failures.Take(8));
                        if (result.Failures.Length > 8) details += Environment.NewLine + $"And {result.Failures.Length - 8} more. See the application log.";
                        MessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine + details,
                            "Connect All", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    connectAllCancellation = null;
                    if (!IsDisposed && !Disposing) connectAllToolStripMenuItem.Text = ConnectAllLabel;
                }
            }
        }

        internal sealed class ConnectAllResult
        {
            internal int Opened { get; }
            internal int Canceled { get; }
            internal int WaitingForSignIn { get; }
            internal int Starting { get; }
            internal string[] Failures { get; }

            internal ConnectAllResult(int requested, SessionLaunchResult[] outcomes)
            {
                Failures = outcomes.Where(outcome => outcome.Status == SessionLaunchStatus.Failed)
                    .Select(outcome => outcome.Error).ToArray();
                Opened = outcomes.Count(outcome => outcome.Status == SessionLaunchStatus.Started);
                WaitingForSignIn = outcomes.Count(outcome => outcome.Status == SessionLaunchStatus.WaitingForSignIn);
                Starting = outcomes.Count(outcome => outcome.Status == SessionLaunchStatus.Starting);
                Canceled = requested - outcomes.Length;
            }
        }

        internal static async Task<ConnectAllResult> RunConnectAllAsync(IReadOnlyList<SessionData> sessions,
            Func<SessionData, Task<SessionLaunchResult>> launch, TimeSpan interval, CancellationToken cancellation)
        {
            long layoutVersion = SuperPuTTY.LayoutWorkspaceVersion;
            var active = new List<Task<SessionLaunchResult>>();
            var attempts = new List<Task<SessionLaunchResult>>();
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(() => canceled.TrySetResult(true)))
            {
                foreach (var session in sessions)
                {
                    active.RemoveAll(attempt => attempt.IsCompleted);
                    if (active.Count == ConnectAllParallelStartups)
                    {
                        await Task.WhenAny(Task.WhenAny(active), canceled.Task);
                        active.RemoveAll(attempt => attempt.IsCompleted);
                    }
                    // The confirmation dialog pumps this continuation while the
                    // old workspace is still visible.
                    Task transition;
                    while (!cancellation.IsCancellationRequested &&
                        (transition = SuperPuTTY.LayoutTransitionCompletion) != null)
                    {
                        await Task.WhenAny(transition, canceled.Task);
                    }
                    if (cancellation.IsCancellationRequested || SuperPuTTY.LayoutWorkspaceVersion != layoutVersion) break;

                    Task<SessionLaunchResult> launchTask = LaunchForBatchAsync(session, launch);
                    active.Add(launchTask);
                    attempts.Add(launchTask);
                    if (attempts.Count < sessions.Count && interval > TimeSpan.Zero)
                    {
                        try { await Task.Delay(interval, cancellation); }
                        catch (OperationCanceledException) { break; }
                    }
                }
                return new ConnectAllResult(sessions.Count, await Task.WhenAll(attempts));
            }
        }

        private static async Task<SessionLaunchResult> LaunchForBatchAsync(SessionData session,
            Func<SessionData, Task<SessionLaunchResult>> launch)
        {
            string id = session.SessionId;
            try
            {
                var result = await launch(session);
                return result.Status == SessionLaunchStatus.Failed
                    ? SessionLaunchResult.Completed($"{id}: {result.Error}") : result;
            }
            catch (Exception ex) when (SuperPuTTY.IsSessionLaunchError(ex))
            {
                Log.Warn("Could not start a session from Connect All.", ex);
                return SessionLaunchResult.Completed($"{id}: The session could not be started.");
            }
        }

        private string ConnectAllLabel => showingSearchResults ? "Connect All Visible Sessions" : "Connect All";

        private void contextMenuStripFolder_Opening(object sender, CancelEventArgs e)
        {
            this.connectAllToolStripMenuItem.Text = connectAllCancellation == null ? ConnectAllLabel : "Cancel Connect All";
            var node = treeView1.SelectedNode;
            bool isRoot = node == nodeRoot;
            renameToolStripMenuItem.Text = isRoot ? "Rename Root" : "Rename";
            renameToolStripMenuItem.Enabled = IsFolderNode(node);
            removeFolderToolStripMenuItem.Enabled = IsFolderNode(node) && !isRoot;
        }

        private void copyHostToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SessionData session = this.SelectedSession;
            if (session == null || String.IsNullOrWhiteSpace(session.Host)) return;
            try
            {
                Clipboard.SetDataObject(session.Host, true, 5, 100);
            }
            catch (System.Runtime.InteropServices.ExternalException ex)
            {
                Log.Warn("Unable to copy session host to clipboard", ex);
                MessageBox.Show(this, "The clipboard is busy. Please try copying again.",
                    "Copy IP/Hostname", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void openHostInBrowserToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Uri uri;
            if (!ExternalApplications.TryGetSessionBrowserUri(SelectedSession, out uri)) return;

            try
            {
                using (var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                })) { }
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException ||
                ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                Log.Warn("Unable to open the session host in the default browser", ex);
                MessageBox.Show(this, "The default browser could not be opened.", "Browser Open IP/Hostname",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void contextMenuStripAddTreeItem_Opening(object sender, CancelEventArgs e)
        {
            SessionData selectedSession = this.SelectedSession;
            this.copyHostToolStripMenuItem.Enabled = selectedSession != null && !String.IsNullOrWhiteSpace(selectedSession.Host);
            this.openHostInBrowserToolStripMenuItem.Enabled = ExternalApplications.TryGetSessionBrowserUri(selectedSession, out _);
            bool isScpSession = selectedSession != null && selectedSession.Proto == ConnectionProtocol.SCP;

            bool canPing = WCMDStartInfo.CanPing(selectedSession);
            string pingLabel = "Ping" + (canPing ? " " + selectedSession.Host.Trim() : "");
            this.pingToolStripMenuItem.Text = pingLabel;
            this.pingContinuouslyToolStripMenuItem.Text = pingLabel + " continuously";
            this.pingExternallyToolStripMenuItem.Text = pingLabel + " externally";
            this.pingToolStripMenuItem.Enabled = canPing;
            this.pingContinuouslyToolStripMenuItem.Enabled = canPing;
            this.pingExternallyToolStripMenuItem.Enabled = canPing;

            // disable file transfers if pscp isn't configured.
            fileBrowserToolStripMenuItem.Enabled = SuperPuTTY.IsScpEnabled;
            this.fileZillaToolStripMenuItem.Enabled = SuperPuTTY.IsFilezillaEnabled;
            this.winSCPToolStripMenuItem.Enabled = SuperPuTTY.IsWinSCPEnabled;
            this.fileZillaToolStripMenuItem.Visible = SuperPuTTY.IsFilezillaEnabled;
            this.winSCPToolStripMenuItem.Visible = SuperPuTTY.IsWinSCPEnabled;

            connectExternalToolStripMenuItem.Enabled = !isScpSession;
            connectInNewSuperPuTTYToolStripMenuItem.Enabled = !SuperPuTTY.Settings.SingleInstanceMode;
        }

        #region Node helpers

        // Index siblings while building the detached tree, then attach them in sorted groups.
        private sealed class SessionTreeBuilder
        {
            private readonly Dictionary<TreeNode, Dictionary<string, TreeNode>> children =
                new Dictionary<TreeNode, Dictionary<string, TreeNode>>();

            internal TreeNode FindChild(TreeNode parent, string name)
            {
                return children.TryGetValue(parent, out var siblings) && siblings.TryGetValue(name, out var node) ? node : null;
            }

            internal void AddChild(TreeNode parent, TreeNode node)
            {
                if (!children.TryGetValue(parent, out var siblings))
                {
                    siblings = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                    children.Add(parent, siblings);
                }
                siblings.Add(node.Name, node);
            }

            internal void AttachChildren(Comparison<TreeNode> compare)
            {
                foreach (var group in children)
                {
                    var nodes = group.Value.Values.ToArray();
                    Array.Sort(nodes, compare);
                    group.Key.Nodes.AddRange(nodes);
                }
            }
        }

        private static TreeNode FindChildNode(TreeNode parent, string name, SessionTreeBuilder builder)
        {
            return builder == null ? parent.Nodes[name] : builder.FindChild(parent, name);
        }

        private void AttachChildNode(TreeNode parent, TreeNode node, SessionTreeBuilder builder)
        {
            if (builder == null) InsertSortedNode(parent, node);
            else builder.AddChild(parent, node);
        }

        private void AddSessionNode(TreeNode parentNode, SessionData session, SessionTreeBuilder builder)
        {
            if (FindChildNode(parentNode, session.SessionName, builder) != null)
            {
                SuperPuTTY.ReportStatus("Node with the same name exists.  New node ({0}) NOT added", session.SessionName);
                return;
            }

            string imageKey = IsValidImage(session.ImageKey) ? session.ImageKey : ImageKeySession;
            var node = new TreeNode(session.SessionName)
            {
                Name = session.SessionName, Tag = session, ImageKey = imageKey, SelectedImageKey = imageKey,
                ContextMenuStrip = contextMenuStripAddTreeItem, ToolTipText = session.ToString()
            };
            AttachChildNode(parentNode, node, builder);
        }

        private TreeNode AddFolderNode(TreeNode parentNode, string nodeName, SessionTreeBuilder builder = null)
        {
            if (FindChildNode(parentNode, nodeName, builder) != null)
            {
                SuperPuTTY.ReportStatus("Node with the same name exists.  New node ({0}) NOT added", nodeName);
                return null;
            }
            if (builder == null) SuperPuTTY.ReportStatus("Adding new folder, {1}.  parent={0}", parentNode.Text, nodeName);
            var node = new TreeNode(nodeName)
            {
                Name = nodeName, ImageKey = ImageKeyFolder, SelectedImageKey = ImageKeyFolder,
                ContextMenuStrip = contextMenuStripFolder
            };
            AttachChildNode(parentNode, node, builder);
            return node;
        }

        bool IsSessionNode(TreeNode node)
        {
            return node != null && node.Tag is SessionData;
        }

        bool IsFolderNode(TreeNode node)
        {
            return node != null && !IsSessionNode(node);
        }

        private void UpdateSessionId(TreeNode parentNode)
        {
            foreach (TreeNode node in parentNode.Nodes)
            {
                if (IsSessionNode(node))
                {
                    UpdateSessionId(node, (SessionData)node.Tag);
                }
                else
                {
                    UpdateSessionId(node);
                }
            }
        }
        private void UpdateSessionId(TreeNode addedNode, SessionData session)
        {
            // set session id as node path
            List<string> parentNodeNames = new List<string>();
            for (TreeNode node = addedNode; node.Parent != null; node = node.Parent)
            {
                parentNodeNames.Add(node.Text);
            }
            parentNodeNames.Reverse();
            String sessionId = String.Join(SessionIdDelim, parentNodeNames.ToArray());
            //Log.InfoFormat("sessionId={0}", sessionId);
            //session.SessionId = sessionId;
            if (session != null) session.SessionId = sessionId;
            //SuperPuTTY.SaveSessions();
            //session.SaveToRegistry();
        }

        TreeNode FindOrCreateParentNode(string sessionId, SessionTreeBuilder builder)
        {
            Log.DebugFormat("Finding Parent Node for sessionId ({0})", sessionId);
            TreeNode nodeParent = this.nodeRoot;

            string[] parts = sessionId.Split(SessionIdDelim.ToCharArray());
            if (parts.Length > 1)
            {
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    string part = parts[i];
                    TreeNode node = FindChildNode(nodeParent, part, builder);
                    if (node == null)
                    {
                        nodeParent = this.AddFolderNode(nodeParent, part, builder);
                    }
                    else if (IsFolderNode(node))
                    {
                        nodeParent = node;
                    }
                }
            }

            Log.DebugFormat("Returning node ({0})", nodeParent.Text);
            return nodeParent;
        }

        TreeNode FindSessionNode(String SessionId)
        {
            Log.DebugFormat("Finding Node for sessionId ({0})", SessionId);
            TreeNode CurrentNode = this.nodeRoot;
            TreeNode NodeToReturn = null;

            if (String.IsNullOrEmpty(SessionId)) return null;
            string[] Parts = SessionId.Split(SessionIdDelim.ToCharArray());
            if (Parts.Length > 0)
            {
                for (int i = 0; i < Parts.Length; i++)
                {
                    string Part = Parts[i];
                    CurrentNode = CurrentNode.Nodes[Part];
                    if (CurrentNode == null)
                    {
                        return null;
                    }
                    else if (i == Parts.Length - 1 && !IsFolderNode(CurrentNode))
                    {
                        NodeToReturn = CurrentNode;
                    }
                }
            }

            Log.DebugFormat("Returning node ({0})", NodeToReturn != null ? NodeToReturn.Text : "null");
            return NodeToReturn;
        }

        public int Compare(object x, object y)
        {
            return CompareNodes((TreeNode)x, (TreeNode)y);
        }

        private int CompareNodes(TreeNode first, TreeNode second)
        {
            if (foldersFirst && IsSessionNode(first) != IsSessionNode(second))
                return IsSessionNode(first) ? 1 : -1;
            return String.Compare(first.Text, second.Text, StringComparison.CurrentCulture);
        }

        private void InsertSortedNode(TreeNode parent, TreeNode node)
        {
            int first = 0;
            int end = parent.Nodes.Count;
            while (first < end)
            {
                int middle = first + (end - first) / 2;
                if (CompareNodes(parent.Nodes[middle], node) <= 0) first = middle + 1;
                else end = middle;
            }
            parent.Nodes.Insert(first, node);
        }


        private void expandAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
              TreeNode node = this.treeView1.SelectedNode;
              if (node != null)
              {
                  node.ExpandAll();
              }
        }

        private void collapseAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TreeNode node = this.treeView1.SelectedNode;
            if (node != null)
            {
                node.Collapse();
                if (node == this.nodeRoot)
                {
                    nodeRoot.Expand();
                }
            }
        }

        void GetAllSessions(TreeNode nodeFolder, List<SessionData> sessions)
        {
            if (nodeFolder != null)
            {
                foreach (TreeNode child in nodeFolder.Nodes)
                {
                    if (IsSessionNode(child))
                    {
                        SessionData session = (SessionData) child.Tag;
                        sessions.Add(session);
                    }
                    else
                    {
                        GetAllSessions(child, sessions);
                    }
                }
            }
        }

        void GetAllNodes(TreeNode node, List<TreeNode> nodes)
        {
            if (node != null)
            {
                foreach (TreeNode child in node.Nodes)
                {
                    if (child.Nodes.Count == 0)
                    {
                        nodes.Add(child);
                    }
                    else
                    {
                        GetAllNodes(child, nodes);
                    }
                }
            }
        }
        #endregion

        #region Drag Drop

        private void treeView1_ItemDrag(object sender, ItemDragEventArgs e)
        {
            // Get the tree
            TreeView tree = (TreeView)sender;

            // Get the node underneath the mouse.
            TreeNode node = e.Item as TreeNode;

            // Start the drag-and-drop operation with a cloned copy of the node.
            //if (node != null && IsSessionNode(node))
            if (node != null && tree.Nodes[0] != node)
            {
                this.treeView1.DoDragDrop(node, DragDropEffects.Copy);
            }
        }

        private void treeView1_DragOver(object sender, DragEventArgs e)
        {
            // Get the tree.
            TreeView tree = (TreeView)sender;

            // Drag and drop denied by default.
            e.Effect = DragDropEffects.None;

            // Is it a valid format?
            TreeNode nodePayload = (TreeNode) e.Data.GetData(typeof(TreeNode));
            if (nodePayload != null)
            {
                // Get the screen point.
                Point pt = new Point(e.X, e.Y);

                // Convert to a point in the TreeView's coordinate system.
                pt = tree.PointToClient(pt);

                TreeNode node = tree.GetNodeAt(pt);
                // Is the mouse over a valid node?
                if (node != null && node != nodePayload && !IsDescendantOf(node, nodePayload))
                {
                    tree.SelectedNode = node;
                    // folder that is not the same parent and new node name is not already present
                    if (IsFolderNode(node) && node != nodePayload.Parent && !node.Nodes.ContainsKey(nodePayload.Text) &&
                        !SuperPuTTY.SessionPathExists(CombineNodePath(node, nodePayload.Text)))
                    {
                        e.Effect = DragDropEffects.Copy;
                    }
                }
            }
        }

        private void treeView1_DragDrop(object sender, DragEventArgs e)
        {
            // Get the tree.
            TreeView tree = (TreeView)sender;

            // Get the screen point.
            Point pt = new Point(e.X, e.Y);

            // Convert to a point in the TreeView's coordinate system.
            pt = tree.PointToClient(pt);

            // Get the node underneath the mouse.
            TreeNode node = tree.GetNodeAt(pt);

            TreeNode payload = e.Data.GetData(typeof(TreeNode)) as TreeNode;
            try
            {
                if (MoveSessionNode(payload, node))
                {
                    ScheduleSessionSave();
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                MessageBox.Show(this, ex.Message, "Move Session", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static bool IsDescendantOf(TreeNode node, TreeNode ancestor)
        {
            for (var current = node; current != null; current = current.Parent)
                if (Object.ReferenceEquals(current, ancestor)) return true;
            return false;
        }

        private static string GetNodePath(TreeNode node)
        {
            var parts = new List<string>();
            for (var current = node; current != null && current.Parent != null; current = current.Parent)
                parts.Insert(0, current.Text);
            return String.Join("/", parts);
        }

        private static string CombineNodePath(TreeNode parent, string name)
        {
            string prefix = GetNodePath(parent);
            return prefix.Length == 0 ? name : prefix + "/" + name;
        }

        private TreeNode FindNode(string path, SessionTreeBuilder builder = null)
        {
            TreeNode node = nodeRoot;
            if (String.IsNullOrEmpty(path)) return node;
            foreach (string part in path.Split('/'))
            {
                node = FindChildNode(node, part, builder);
                if (node == null) return null;
            }
            return node;
        }

        private static IEnumerable<string> GetExpandedPaths(TreeNode node)
        {
            if (node == null) yield break;
            if (node.IsExpanded) yield return GetNodePath(node);
            foreach (TreeNode child in node.Nodes)
                if (!(child.Tag is SessionData))
                    foreach (string path in GetExpandedPaths(child)) yield return path;
        }

        private static IEnumerable<string> GetEmptyFolderPaths(TreeNode root)
        {
            if (root == null) yield break;
            foreach (TreeNode child in root.Nodes)
            {
                if (child.Tag is SessionData) continue;
                if (child.Nodes.Count == 0) yield return GetNodePath(child);
                else foreach (string path in GetEmptyFolderPaths(child)) yield return path;
            }
        }

        private void RestoreExpandedPaths(IEnumerable<string> paths, SessionTreeBuilder builder = null)
        {
            foreach (string path in paths) FindNode(path, builder)?.Expand();
        }

        private static void ExpandPopulatedFolders(TreeNode node)
        {
            if (node.Nodes.Count == 0) return;
            node.Expand();
            foreach (TreeNode child in node.Nodes)
                if (!(child.Tag is SessionData)) ExpandPopulatedFolders(child);
        }

        internal void RenameFolderNode(TreeNode node, string name)
        {
            if (!IsFolderNode(node) || node == nodeRoot || String.IsNullOrWhiteSpace(name) || name.Contains("/"))
                throw new ArgumentException("A valid folder name is required.");
            if (node.Parent.Nodes.ContainsKey(name) && node.Parent.Nodes[name] != node)
                throw new InvalidOperationException("A node with the same name exists.");
            string path = CombineNodePath(node.Parent, name);
            string oldPath = GetNodePath(node);
            var expandedPaths = GetExpandedPaths(node).Select(p => path + p.Substring(oldPath.Length)).ToList();
            if (SuperPuTTY.MoveSessionFolder(oldPath, path) == 0)
            {
                var parent = node.Parent;
                node.Remove();
                node.Text = name;
                node.Name = name;
                InsertSortedNode(parent, node);
            }
            RestoreExpandedPaths(expandedPaths);
            treeView1.SelectedNode = FindNode(path);
        }

        internal bool MoveSessionNode(TreeNode payload, TreeNode target)
        {
            if (payload == null || payload == nodeRoot || !IsFolderNode(target) ||
                payload.Parent == target || IsDescendantOf(target, payload)) return false;
            string path = CombineNodePath(target, payload.Text);
            if (target.Nodes.ContainsKey(payload.Text) || SuperPuTTY.SessionPathExists(path))
                throw new InvalidOperationException("A node with the same name exists at the destination.");
            string oldPath = GetNodePath(payload);
            var expandedPaths = GetExpandedPaths(payload).Select(p => path + p.Substring(oldPath.Length)).ToList();
            if (IsSessionNode(payload))
                SuperPuTTY.MoveSavedSession((SessionData)payload.Tag, path);
            else if (SuperPuTTY.MoveSessionFolder(oldPath, path) == 0)
            {
                payload.Remove();
                InsertSortedNode(target, payload);
            }
            RestoreExpandedPaths(expandedPaths);
            treeView1.SelectedNode = FindNode(path);
            treeView1.SelectedNode?.EnsureVisible();
            return true;
        }

        #endregion

        public void resetFoldersChildrenPaths(TreeNode nodePayload)
        {
            // A caller may already have moved the displayed folder. Recover its old
            // model prefix from a descendant, including siblings hidden by filtering.
            var leaves = new List<TreeNode>();
            GetAllNodes(nodePayload, leaves);
            var leaf = leaves.FirstOrDefault(IsSessionNode);
            string path = GetNodePath(nodePayload);
            if (leaf != null)
            {
                var session = (SessionData)leaf.Tag;
                string suffix = GetNodePath(leaf).Substring(path.Length);
                if (suffix.Length > 0 && session.SessionId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                    Object.ReferenceEquals(SuperPuTTY.GetSessionById(session.SessionId), session))
                {
                    SuperPuTTY.MoveSessionFolder(session.SessionId.Substring(0, session.SessionId.Length - suffix.Length), path);
                    return;
                }
            }
            UpdateSessionId(nodePayload);
        }

        private async void timerDelayedSave_Tick(object sender, EventArgs e)
        {
            timerDelayedSave.Stop();
            if (!SuperPuTTY.HasPendingSessionMoves || SuperPuTTY.IsSessionWriteInProgress) return;
            if (await FlushPendingSessionSaveAsync(SuperPuTTY.SaveSessionsAsync))
                SuperPuTTY.ReportStatus("Saved Sessions after Drag-Drop @ {0}", DateTime.Now);
            else
                SuperPuTTY.ReportStatus("Moved sessions have not been saved: {0}", sessionSaveError);
        }

        internal void ScheduleSessionSave()
        {
            timerDelayedSave.Stop();
            if (SuperPuTTY.HasPendingSessionMoves) timerDelayedSave.Start();
        }

        internal void PauseDelayedSessionSave() { timerDelayedSave.Stop(); }

        internal bool FlushPendingSessionSave()
        {
            return FlushPendingSessionSaveAsync(() =>
            {
                SuperPuTTY.SaveSessions();
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        }

        private async Task<bool> FlushPendingSessionSaveAsync(Func<Task> save)
        {
            if (!SuperPuTTY.HasPendingSessionMoves) return true;
            try
            {
                await save();
                timerDelayedSave.Stop();
                sessionSaveError = null;
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException ||
                ex is System.IO.InvalidDataException || ex is ArgumentException || ex is InvalidOperationException ||
                ex is System.Security.SecurityException)
            {
                sessionSaveError = ex.Message;
                Log.Warn("Moved sessions could not be saved; changes remain pending.", ex);
                return false;
            }
        }

        #region Icon
        bool IsValidImage(string imageKey)
        {
            bool valid = false;
            if (!string.IsNullOrEmpty(imageKey))
            {
                valid = this.treeView1.ImageList.Images.ContainsKey(imageKey);
                if (!valid)
                {
                    Log.WarnFormat("Missing icon, {0}", imageKey);
                }
            }
            return valid;
        }


        #endregion

        #region Search
        private void txtSearch_TextChanged(object sender, EventArgs e)
        {
            this.searchTimer.Stop();
            if (SuperPuTTY.Settings.FilterSessionsOnChange)
                this.searchTimer.Start();
        }

        private void searchTimer_Tick(object sender, EventArgs e)
        {
            if (SuperPuTTY.Settings.FilterSessionsOnChange)
                this.ApplySearch(this.txtSearch.Text);
            else
                this.searchTimer.Stop();
        }

        private void txtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Enter:
                    if (this.ApplySearch(this.txtSearch.Text) && SuperPuTTY.Settings.FilterSessionsOnChange)
                        treeView1.Focus();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    break;
                case Keys.Escape:
                    this.ClearSearch();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    break;
            }
        }

        private void btnSearch_Click(object sender, EventArgs e)
        {
            this.ApplySearch(this.txtSearch.Text);
        }

        private void btnClear_Click(object sender, EventArgs e)
        {
            this.ClearSearch();
        }

        private void ClearSearch()
        {
            this.txtSearch.Text = "";
            this.ApplySearch("");
        }
        private bool ApplySearch(string txt, bool sortChanged = false)
        {
            this.searchTimer.Stop();
            searchQuery = txt ?? String.Empty;
            Log.InfoFormat("Applying Search: txt={0}.", txt);

            SearchFilter searchFilter = new SearchFilter(SuperPuTTY.Settings.SessionsSearchMode, txt);
            bool hasQuery = !String.IsNullOrEmpty(txt);
            var matches = new HashSet<SessionData>();
            if (searchFilter.Error == null)
            {
                // Validate the whole search before replacing any visible results.
                foreach (var session in SuperPuTTY.GetAllSessions())
                {
                    if (!hasQuery || searchFilter.IsMatch(session)) matches.Add(session);
                    if (searchFilter.Error != null) break;
                }
            }
            this.searchError.SetError(this.txtSearch, searchFilter.Error ?? String.Empty);
            if (searchFilter.Error != null) return false;

            this.filter = hasQuery ? new Func<SessionData, bool>(searchFilter.IsMatch) : null;
            this.showingSearchResults = hasQuery;

            var displayed = new List<SessionData>();
            GetAllSessions(nodeRoot, displayed);
            if (sortChanged || displayed.Count != matches.Count || displayed.Any(session => !matches.Contains(session)))
                LoadSessions(preserveEmptyFolders: true, match: matches.Contains);

            if (showingSearchResults) ExpandPopulatedFolders(nodeRoot);
            else this.ExpandInitialTree();
            return true;
        }

        public enum SearchMode
        {
            CaseSensitive, CaseInSensitive, Regex
        }

        public class SearchFilter
        {
            public SearchFilter(string mode, string filter)
            {
                this.Mode = FormUtils.SafeParseEnum(mode, true, SearchMode.CaseSensitive);
                this.Filter = filter ?? String.Empty;
                if (this.Mode == SearchMode.Regex)
                {
                    try
                    {
                        this.Regex = new Regex(this.Filter, RegexOptions.None, TimeSpan.FromMilliseconds(100));
                    }
                    catch (ArgumentException ex)
                    {
                        Error = "Invalid regular expression. " + ex.Message;
                    }
                }
            }
            public bool IsMatch(SessionData s)
            {
                if (s == null) return false;
                string name = s.SessionName ?? String.Empty;
                string host = s.Host ?? String.Empty;
                string filter = this.Filter ?? String.Empty;
                if (this.Mode == SearchMode.Regex)
                {
                    try { return this.Regex != null && this.Regex.IsMatch(name); }
                    catch (RegexMatchTimeoutException)
                    {
                        Error = "The regular expression took too long to match.";
                        this.Regex = null;
                        return false;
                    }
                }
                var comparison = this.Mode == SearchMode.CaseInSensitive
                    ? StringComparison.CurrentCultureIgnoreCase : StringComparison.Ordinal;
                return name.IndexOf(filter, comparison) >= 0 || host.IndexOf(filter, comparison) >= 0;
            }
            public SearchMode Mode { get; set; }
            public string Filter { get; set; }
            public Regex Regex { get; set; }
            internal string Error { get; private set; }
        }
        #endregion

        #region Key Handling
        private void treeView1_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == (char)13 && IsSessionNode(this.treeView1.SelectedNode))
            {
                if (Control.ModifierKeys == Keys.None)
                {
                    treeView1_NodeMouseDoubleClick(null, null);
                    e.Handled = true;
                }
                else if (Control.ModifierKeys == Keys.Shift)
                {
                    CreateOrEditSessionToolStripMenuItem_Click(this.settingsToolStripMenuItem, e);
                    e.Handled = true;
                }
            }
        }
        #endregion

        private void winSCPToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SessionData session = (SessionData)treeView1.SelectedNode.Tag;
            ExternalApplications.openWinSCP(session);
        }

        private void fileZillaToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SessionData session = (SessionData)treeView1.SelectedNode.Tag;
            ExternalApplications.openFileZilla(session); 
        }

    }

}
