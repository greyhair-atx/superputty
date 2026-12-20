using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NUnit.Framework;
using SuperPutty;
using SuperPutty.Data;
using WeifenLuo.WinFormsUI.Docking;
using App = SuperPutty.SuperPuTTY;

namespace SuperPuttyUnitTests
{
    [TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
    public class SessionCatalogHandlingTests
    {
        private App.PreparedCatalog original;
        private string originalFolder;
        private string directory;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [SetUp]
        public void SetUp()
        {
            original = App.CaptureCatalog();
            originalFolder = App.Settings.SettingsFolder;
            App.ReplaceSessionCatalog(new SessionData[0]);
            directory = Path.Combine(Path.GetTempPath(), "SuperPutty-SessionCatalog-" + Guid.NewGuid());
            Directory.CreateDirectory(directory);
            App.Settings.SettingsFolder = directory;
            App.LoadInitialSessions();
        }

        [TearDown]
        public void TearDown()
        {
            App.AcceptCatalog(original, true);
            App.Settings.SettingsFolder = originalFolder;
            Directory.Delete(directory, true);
        }

        private static SessionData Session(string id)
        {
            return new SessionData { SessionName = SessionData.GetSessionNameFromId(id), SessionId = id, Host = "example.invalid" };
        }
        private static TreeNode Root(SessionTreeview view)
        {
            return (TreeNode)typeof(SessionTreeview).GetField("nodeRoot", Private).GetValue(view);
        }
        private static void Filter(SessionTreeview view, string query)
        {
            typeof(SessionTreeview).GetMethod("ApplySearch", Private).Invoke(view, new object[] { query, false });
        }
        private static int Callbacks(SessionData session, object view)
        {
            return session.OnPropertyChanged == null ? 0 : session.OnPropertyChanged.GetInvocationList().Count(d => ReferenceEquals(d.Target, view));
        }

        private static bool ValidateEditorName(SessionTreeview view, TreeNode parent, TreeNode node, string text)
        {
            var session = node == null ? new SessionData() : (SessionData)((SessionData)node.Tag).Clone();
            using (var icons = new ImageList())
            using (var editor = new dlgEditSession(session, icons))
            {
                var name = (TextBox)typeof(dlgEditSession).GetField("textBoxSessionName", Private).GetValue(editor);
                name.Text = text;
                editor.SessionNameValidator = delegate(string value, out string error)
                {
                    object[] parameters = { parent, node, value, null };
                    bool valid = (bool)typeof(SessionTreeview).GetMethod("ValidateSessionNameChange", Private).Invoke(view, parameters);
                    error = (string)parameters[3];
                    return valid;
                };
                var args = new System.ComponentModel.CancelEventArgs();
                typeof(dlgEditSession).GetMethod("textBoxSessionName_Validating", Private)
                    .Invoke(editor, new object[] { name, args });
                return !args.Cancel;
            }
        }

        [TestCase("<SessionData/>")]
        [TestCase("<SessionData SessionId='MissingName'/>")]
        [TestCase("<SessionData SessionId='Folder//Child' SessionName='Child'/>")]
        [TestCase("<SessionData SessionId='Other' SessionName='Shared'/>")]
        [TestCase("<SessionData SessionId='Folder/Other' SessionName='Shared'/>")]
        [TestCase("<SessionData SessionId='Valid' SessionName='Valid'/>")]
        [TestCase("<SessionData SessionId='valid' SessionName='valid'/>")]
        public void InvalidReloadPreservesOriginalCatalogAndTree(string invalid)
        {
            var saved = Session("Original"); App.AddSession(saved);
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                File.WriteAllText(Path.Combine(directory, "Sessions.XML"),
                    "<ArrayOfSessionData><SessionData SessionId='Valid' SessionName='Valid'/>" + invalid + "</ArrayOfSessionData>");
                Assert.DoesNotThrow(App.LoadSessions);
                Assert.AreEqual(1, App.GetAllSessions().Count);
                Assert.AreSame(saved, App.GetSessionById("Original"));
                Assert.AreSame(saved, Root(view).Nodes["Original"].Tag);
                Assert.AreEqual(1, Callbacks(saved, view));
            }
        }

        [Test]
        public void ValidReloadRefreshesOpenTreeAndReleasesOldSessions()
        {
            var old = Session("Old"); App.AddSession(old);
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                File.WriteAllText(Path.Combine(directory, "Sessions.XML"),
                    "<ArrayOfSessionData><SessionData SessionId='New' SessionName='New'/></ArrayOfSessionData>");
                App.LoadSessions();
                Assert.IsNull(App.GetSessionById("Old"));
                Assert.IsNotNull(Root(view).Nodes["New"]);
                Assert.AreEqual(0, Callbacks(old, view));
                Assert.AreEqual(1, Callbacks(App.GetSessionById("New"), view));
            }
        }

        [Test]
        public void SessionAndFolderPathConflictCannotReplaceCatalog()
        {
            var old = Session("Old"); App.AddSession(old);
            Assert.Throws<InvalidDataException>(() => App.ReplaceSessionCatalog(new[] { Session("Folder"), Session("Folder/Child") }));
            Assert.AreSame(old, App.GetSessionById("Old"));
        }

        [Test]
        public void CaseConflictsAreRejectedAndImportNamesBecomeUnique()
        {
            var saved = Session("Server"); Assert.IsTrue(App.AddSession(saved));
            Assert.IsFalse(App.AddSession(Session("server")));
            Assert.AreSame(saved, App.GetSessionById("SERVER"));
            var imported = Session("server");
            App.ImportSessions(new List<SessionData> { imported }, null, delegate { });
            Assert.AreEqual("server-1", imported.SessionId);
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
                Assert.AreEqual(2, Root(view).Nodes.Count);
        }

        [Test]
        public void PathChecksUseCaseInsensitiveFolderBoundariesAndIgnoreOnlyTheSelectedSession()
        {
            var child = Session("Ops/A");
            var sibling = Session("Ops-/Elsewhere");
            var other = Session("Ops2/Other");
            App.ReplaceSessionCatalog(new[] { child, sibling, other });

            Assert.That(App.GetSessionsInFolder("ops"), Is.EqualTo(new[] { child }));
            Assert.That(App.SessionPathExists("oPs"), Is.True);
            Assert.That(App.SessionPathExists("OP"), Is.False);
            Assert.That(App.SessionPathConflicts("ops", child), Is.False);
            Assert.That(App.SessionPathConflicts("ops/a/child"), Is.True);
            Assert.That(App.SessionPathConflicts("ops/a/child", child), Is.False);
            Assert.That(App.SessionPathConflicts("ops/AB"), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ImportPublishesOneTreeUpdateAndRollsBackFailedSaves(bool failSave)
        {
            var saved = Session("Imported/Server");
            App.ReplaceSessionCatalog(new[] { saved });
            var first = Session("server");
            var second = Session("Server");
            var incoming = new List<SessionData> { first, second };
            var notifications = new List<ListChangedType>();
            ListChangedEventHandler onChange = (sender, args) => notifications.Add(args.ListChangedType);
            App.Sessions.ListChanged += onChange;
            try
            {
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    Root(view).Nodes.Add("Empty", "Empty");
                    void Persist()
                    {
                        Assert.That(notifications, Is.Empty);
                        Assert.That(App.GetSessionById("Imported/server-1"), Is.SameAs(first));
                        Assert.That(App.GetSessionById("Imported/Server-2"), Is.SameAs(second));
                        if (failSave)
                        {
                            incoming.Clear();
                            throw new IOException("Save failed.");
                        }
                    }

                    if (failSave)
                    {
                        Assert.Throws<IOException>(() => App.ImportSessions(incoming, "Imported", Persist));
                        Assert.That(first.SessionId, Is.EqualTo("server"));
                        Assert.That(second.SessionId, Is.EqualTo("Server"));
                        Assert.That(App.GetAllSessions(), Is.EqualTo(new[] { saved }));
                    }
                    else
                        App.ImportSessions(incoming, "Imported", Persist);

                    Assert.That(notifications, Is.EqualTo(new[] { ListChangedType.Reset }));
                    Assert.That(Root(view).Nodes["Empty"], Is.Not.Null);
                    Assert.That(Root(view).Nodes["Imported"].Nodes.Count, Is.EqualTo(failSave ? 1 : 3));
                }
            }
            finally { App.Sessions.ListChanged -= onChange; }
        }

        [TestCase("Folder", "folder/Child")]
        [TestCase("Folder/Child", "folder")]
        public void AddingSessionCannotHideAnotherSessionAsAFolder(string existing, string added)
        {
            var saved = Session(existing);
            Assert.IsTrue(App.AddSession(saved));
            Assert.IsFalse(App.AddSession(Session(added)));
            Assert.That(App.GetAllSessions(), Is.EqualTo(new[] { saved }));
        }

        [Test]
        public void SearchesPreserveEmptyFoldersWithoutBringingBackFilteredSessions()
        {
            App.ReplaceSessionCatalog(new[] { Session("First"), Session("Hidden") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Root(view).Nodes.Add("Empty", "Empty").Nodes.Add("Nested", "Nested");

                Filter(view, "First");
                Assert.That(Root(view).Nodes["First"], Is.Not.Null);
                Assert.That(Root(view).Nodes["Hidden"], Is.Null);
                Filter(view, "No matching session");
                Filter(view, "");

                Assert.That(Root(view).Nodes["Hidden"], Is.Not.Null);
                Assert.That(Root(view).Nodes["Empty"]?.Nodes["Nested"], Is.Not.Null);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RenamingTheRootChangesOnlyItsLabelAndRollsBackOnSaveFailure(bool failSave)
        {
            string originalLabel = App.Settings.SessionsTreeRootLabel;
            try
            {
                App.Settings.SessionsTreeRootLabel = String.Empty;
                var session = Session("Folder/Alpha");
                App.ReplaceSessionCatalog(new[] { session });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    var root = Root(view);
                    Assert.That(root.Text, Is.EqualTo("/root"));
                    ((TreeView)view.Controls.Find("treeView1", true).Single()).SelectedNode = root;
                    typeof(SessionTreeview).GetMethod("contextMenuStripFolder_Opening", Private)
                        .Invoke(view, new object[] { view, new CancelEventArgs() });
                    var rename = (ToolStripMenuItem)root.ContextMenuStrip.Items["renameToolStripMenuItem"];
                    Assert.That(rename.Text, Is.EqualTo("Rename Root"));
                    Assert.That(rename.Enabled, Is.True);
                    Assert.That(root.ContextMenuStrip.Items["removeFolderToolStripMenuItem"].Enabled, Is.False);

                    void Save()
                    {
                        Assert.That(App.Settings.SessionsTreeRootLabel, Is.EqualTo("/Team/Servers"));
                        if (failSave) throw new IOException("Could not save the label.");
                    }

                    if (failSave)
                        Assert.Throws<IOException>(() => view.RenameRoot("/Team/Servers", Save));
                    else
                        view.RenameRoot("/Team/Servers", Save);

                    Assert.That(Root(view).Text, Is.EqualTo(failSave ? "/root" : "/Team/Servers"));
                    Assert.That(App.Settings.SessionsTreeRootLabel, Is.EqualTo(failSave ? String.Empty : "/Team/Servers"));
                    Filter(view, "missing");
                    Filter(view, "Alpha");
                    Assert.That(Root(view).Text, Is.EqualTo(failSave ? "/root" : "/Team/Servers"));
                    Assert.That(Root(view).Nodes["Folder"].Nodes["Alpha"].Tag, Is.SameAs(session));
                    Assert.That(session.SessionId, Is.EqualTo("Folder/Alpha"));
                }
            }
            finally { App.Settings.SessionsTreeRootLabel = originalLabel; }
        }

        [Test]
        public void RootLabelsPreserveSpacesAndFitTheWindowsTreeDisplay()
        {
            string originalLabel = App.Settings.SessionsTreeRootLabel;
            try
            {
                string legacyPrefix = new string('x', 259);
                string legacyLabel = legacyPrefix + "\U0001F4BB";
                App.Settings.SessionsTreeRootLabel = legacyLabel;
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    Assert.That(Root(view).Text, Is.EqualTo(legacyPrefix));
                    Assert.That(App.Settings.SessionsTreeRootLabel, Is.EqualTo(legacyLabel));

                    view.RenameRoot("  my cool sessions  ", () => { });
                    Assert.That(Root(view).Text, Is.EqualTo("my cool sessions"));
                    Assert.That(App.Settings.SessionsTreeRootLabel, Is.EqualTo("my cool sessions"));

                    string prefix = "my sessions ";
                    string limit = prefix + new string('x', 260 - prefix.Length);
                    view.RenameRoot(limit, () => { });
                    Assert.That(Root(view).Text, Is.EqualTo(limit));
                    Assert.Throws<ArgumentException>(() => view.RenameRoot(limit + "x", () => Assert.Fail("An overlong label must not be saved.")));
                    Assert.That(App.Settings.SessionsTreeRootLabel, Is.EqualTo(limit));
                }
            }
            finally { App.Settings.SessionsTreeRootLabel = originalLabel; }
        }

        [TestCase(false, "alpha West")]
        [TestCase(true, "Alpha East")]
        public void ChangingSearchModeReappliesTheCurrentSearch(bool liveFilter, string expected)
        {
            string originalMode = App.Settings.SessionsSearchMode;
            bool originalLiveFilter = App.Settings.FilterSessionsOnChange;
            try
            {
                App.Settings.SessionsSearchMode = "CaseInSensitive";
                App.Settings.FilterSessionsOnChange = liveFilter;
                App.ReplaceSessionCatalog(new[] { Session("Alpha East"), Session("alpha West") });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    var search = (TextBox)view.Controls.Find("txtSearch", true).Single();
                    search.Text = "alpha";
                    PressSearchKey(search, Keys.Enter);
                    Assert.That(Root(view).Nodes.Count, Is.EqualTo(2));

                    search.Text = "East";
                    App.Settings.SessionsSearchMode = "CaseSensitive";
                    typeof(SessionTreeview).GetMethod("Settings_SettingsApplied", Private)
                        .Invoke(view, new object[] { App.Settings, EventArgs.Empty });

                    Assert.That(Root(view).Nodes.Cast<TreeNode>().Select(node => node.Text), Is.EqualTo(new[] { expected }));
                }
            }
            finally
            {
                App.Settings.SessionsSearchMode = originalMode;
                App.Settings.FilterSessionsOnChange = originalLiveFilter;
            }
        }

        [TestCase(false, "April", "July", "november")]
        [TestCase(true, "July", "november", "April")]
        public void SessionTreeSortsFoldersAndSessionsDuringRebuildAndInsertion(bool foldersFirst, params string[] expected)
        {
            bool original = App.Settings.SessiontreeShowFoldersFirst;
            try
            {
                App.Settings.SessiontreeShowFoldersFirst = foldersFirst;
                App.ReplaceSessionCatalog(new[] { Session("November/Zulu"), Session("April"), Session("november/Alpha") });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    Assert.That(App.AddSession(Session("July/Beta")), Is.True);
                    var root = Root(view);
                    Assert.That(root.Nodes.Cast<TreeNode>().Select(node => node.Text), Is.EqualTo(expected));
                    Assert.That(root.Nodes["November"].Nodes.Cast<TreeNode>().Select(node => node.Text),
                        Is.EqualTo(new[] { "Alpha", "Zulu" }));
                }
            }
            finally { App.Settings.SessiontreeShowFoldersFirst = original; }
        }

        [Test]
        public void InvalidRegexKeepsThePreviousResultsAndShowsAnError()
        {
            string originalMode = App.Settings.SessionsSearchMode;
            try
            {
                App.Settings.SessionsSearchMode = "Regex";
                App.ReplaceSessionCatalog(new[] { Session("Alpha"), Session("Beta") });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    var search = (TextBox)view.Controls.Find("txtSearch", true).Single();
                    var error = (ErrorProvider)typeof(SessionTreeview).GetField("searchError", Private).GetValue(view);

                    Filter(view, "^Alpha$");
                    Filter(view, "[");

                    Assert.That(error.GetError(search), Does.Contain("Invalid regular expression"));
                    Assert.That(Root(view).Nodes["Alpha"], Is.Not.Null);
                    Assert.That(Root(view).Nodes["Beta"], Is.Null);
                    Filter(view, "^Beta$");
                    Assert.That(error.GetError(search), Is.Empty);
                    Assert.That(Root(view).Nodes["Beta"], Is.Not.Null);
                }
            }
            finally { App.Settings.SessionsSearchMode = originalMode; }
        }

        [Test]
        public void FolderMenuLabelsConnectAllAccordingToTheAppliedSearch()
        {
            App.ReplaceSessionCatalog(new[] { Session("Folder/Alpha"), Session("Folder/Beta") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                var item = (ToolStripMenuItem)typeof(SessionTreeview).GetField("connectAllToolStripMenuItem", Private).GetValue(view);
                var opening = typeof(SessionTreeview).GetMethod("contextMenuStripFolder_Opening", Private);
                var arguments = new object[] { view, new CancelEventArgs() };

                Filter(view, "Alpha");
                opening.Invoke(view, arguments);
                Assert.That(item.Text, Is.EqualTo("Connect All Visible Sessions"));
                Assert.That(Root(view).Nodes["Folder"].Nodes.Count, Is.EqualTo(1));

                Filter(view, "");
                opening.Invoke(view, arguments);
                Assert.That(item.Text, Is.EqualTo("Connect All"));
                Assert.That(Root(view).Nodes["Folder"].Nodes.Count, Is.EqualTo(2));
            }
        }

        [Test]
        public void SearchesWithTheSameMatchesKeepTheExistingTree()
        {
            App.ReplaceSessionCatalog(new[] { Session("Folder/Alpha") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                var root = Root(view);
                Filter(view, "Alpha");
                Assert.That(Root(view), Is.SameAs(root));
                Filter(view, "No matches");
                Assert.That(Root(view).Nodes["Folder"], Is.Null);
                Filter(view, "");
                Assert.That(Root(view).Nodes["Folder"].Nodes["Alpha"], Is.Not.Null);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TypingFiltersOnlyWhenEnabledAndUsesTheLatestQuery(bool liveFilter)
        {
            bool originalSetting = App.Settings.FilterSessionsOnChange;
            try
            {
                App.Settings.FilterSessionsOnChange = liveFilter;
                App.ReplaceSessionCatalog(new[] { Session("Alpha"), Session("Beta") });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    var search = (TextBox)view.Controls.Find("txtSearch", true).Single();
                    var timer = (System.Windows.Forms.Timer)typeof(SessionTreeview).GetField("searchTimer", Private).GetValue(view);
                    int updates = 0;
                    view.SelectionChanged += session => updates++;

                    search.Text = "Alpha";
                    search.Text = "Beta";
                    Assert.That(updates, Is.Zero);
                    Assert.That(timer.Enabled, Is.EqualTo(liveFilter));

                    if (liveFilter)
                    {
                        Assert.That(SpinWait.SpinUntil(() =>
                        {
                            Application.DoEvents();
                            return updates > 0;
                        }, 5000), Is.True);
                    }
                    else
                    {
                        PressSearchKey(search, Keys.Enter);
                    }

                    Assert.That(updates, Is.EqualTo(1));
                    Assert.That(timer.Enabled, Is.False);
                    Assert.That(Root(view).Nodes["Alpha"], Is.Null);
                    Assert.That(Root(view).Nodes["Beta"], Is.Not.Null);
                }
            }
            finally { App.Settings.FilterSessionsOnChange = originalSetting; }
        }

        [Test]
        public void EnterAndEscapeApplyImmediatelyAndCancelPendingFiltering()
        {
            bool originalSetting = App.Settings.FilterSessionsOnChange;
            try
            {
                App.Settings.FilterSessionsOnChange = true;
                App.ReplaceSessionCatalog(new[] { Session("Alpha"), Session("Beta") });
                using (var dock = new DockPanel())
                using (var view = new SessionTreeview(dock))
                {
                    var search = (TextBox)view.Controls.Find("txtSearch", true).Single();
                    var timer = (System.Windows.Forms.Timer)typeof(SessionTreeview).GetField("searchTimer", Private).GetValue(view);
                    search.Text = "Alpha";
                    Assert.That(timer.Enabled, Is.True);
                    PressSearchKey(search, Keys.Enter);
                    Assert.That(Root(view).Nodes["Beta"], Is.Null);
                    Assert.That(timer.Enabled, Is.False);

                    search.Text = "Beta";
                    Assert.That(timer.Enabled, Is.True);
                    PressSearchKey(search, Keys.Escape);
                    Assert.That(search.Text, Is.Empty);
                    Assert.That(Root(view).Nodes.Count, Is.EqualTo(2));
                    Assert.That(timer.Enabled, Is.False);
                }
            }
            finally { App.Settings.FilterSessionsOnChange = originalSetting; }
        }

        private static void PressSearchKey(TextBox search, Keys key)
        {
            var args = new KeyEventArgs(key);
            typeof(Control).GetMethod("OnKeyDown", Private).Invoke(search, new object[] { args });
            Assert.That(args.SuppressKeyPress, Is.True);
        }

        [TestCase("edit")]
        [TestCase("delete")]
        [TestCase("change to SCP")]
        public void ReconnectChecksTheSavedSessionAgainAfterClientCleanup(string change)
        {
            var saved = Session("Reconnect");
            saved.Proto = ConnectionProtocol.WINCMD;
            App.ReplaceSessionCatalog(new[] { saved });
            using (var tab = new ctlPuttyPanel(saved, null))
            {
                var previous = tab.AppPanel;
                var startup = (TaskCompletionSource<string>)typeof(ctlPuttyPanel).GetField("startup", Private).GetValue(tab);
                startup.TrySetResult(null);
                var cleanup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                typeof(ApplicationPanel).GetProperty("ProcessCleanup", Private).SetValue(previous, cleanup.Task);

                Task reconnect = tab.ReconnectWithSavedSettingsAsync();
                Assert.That(reconnect.IsCompleted, Is.False);
                if (change == "edit") saved.Host = "new.example.invalid";
                else if (change == "delete") App.RemoveSession(saved.SessionId);
                else saved.Proto = ConnectionProtocol.SCP;
                cleanup.SetResult(true);

                Assert.That(SpinWait.SpinUntil(() =>
                {
                    Application.DoEvents();
                    return reconnect.IsCompleted;
                }, 5000), Is.True);
                reconnect.GetAwaiter().GetResult();

                if (change == "edit")
                {
                    Assert.That(tab.AppPanel, Is.Not.Null.And.Not.SameAs(previous));
                    Assert.That(tab.Session.Host, Is.EqualTo("new.example.invalid"));
                }
                else
                {
                    Assert.That(tab.AppPanel, Is.Null);
                    var error = tab.Controls.OfType<FlowLayoutPanel>().Single();
                    Assert.That(error.Controls.OfType<Button>().Select(button => button.Text), Is.EqualTo(new[] { "Close" }));
                }
            }
        }

        [Test]
        public void FilteredFolderMoveIncludesHiddenSessions()
        {
            var visible = Session("Folder/Visible"); var hidden = Session("Folder/Nested/Hidden");
            App.ReplaceSessionCatalog(new[] { visible, hidden });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Filter(view, "Visible");
                var root = Root(view); var target = root.Nodes.Add("Target", "Target");
                Assert.IsTrue(view.MoveSessionNode(root.Nodes["Folder"], target));
                Assert.AreEqual("Target/Folder/Visible", visible.SessionId);
                Assert.AreEqual("Target/Folder/Nested/Hidden", hidden.SessionId);
                Assert.IsNull(App.GetSessionById("Folder/Nested/Hidden"));
                Assert.AreSame(hidden, App.GetSessionById("target/folder/nested/hidden"));
                Filter(view, "");
                Assert.IsNotNull(Root(view).Nodes["Target"].Nodes["Folder"].Nodes["Nested"].Nodes["Hidden"]);
            }
        }

        [Test]
        public void FilteredFolderRenameAndDeleteIncludeHiddenSessions()
        {
            var visible = Session("Folder/Visible"); var hidden = Session("Folder/Hidden"); var other = Session("Other/Keep");
            App.ReplaceSessionCatalog(new[] { visible, hidden, other });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Filter(view, "Visible");
                view.RenameFolderNode(Root(view).Nodes["Folder"], "Renamed");
                Assert.AreEqual("Renamed/Hidden", hidden.SessionId);
                Assert.AreEqual(2, App.GetSessionsInFolder("Renamed").Count);
                App.RemoveSessionFolder("Renamed");
                Assert.That(App.GetAllSessions(), Is.EqualTo(new[] { other }));
                Assert.IsNull(Root(view).Nodes["Renamed"]);
            }
        }

        [Test]
        public void HiddenDestinationConflictLeavesCatalogAndTreeUnchanged()
        {
            var visible = Session("Folder/Visible"); var hidden = Session("Taken/Hidden");
            App.ReplaceSessionCatalog(new[] { visible, hidden });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Filter(view, "Visible");
                Assert.Throws<InvalidOperationException>(() => view.RenameFolderNode(Root(view).Nodes["Folder"], "Taken"));
                Assert.AreEqual("Folder/Visible", visible.SessionId);
                Assert.AreEqual("Taken/Hidden", hidden.SessionId);
                Assert.IsNotNull(Root(view).Nodes["Folder"]);
            }
        }

        [Test]
        public void ModelMoveRollsBackCanceledSessionIdChanges()
        {
            var first = Session("Folder/A"); var second = Session("Folder/B");
            App.ReplaceSessionCatalog(new[] { first, second });
            second.OnPropertyChanging += delegate(SessionData s, string property, object value, ref bool cancel)
            { if (property == "SessionId" && (string)value == "Target/B") cancel = true; };
            Assert.Throws<InvalidOperationException>(() => App.MoveSessionFolder("Folder", "Target"));
            Assert.AreEqual("Folder/A", first.SessionId);
            Assert.AreEqual("Folder/B", second.SessionId);
            Assert.AreSame(first, App.GetSessionById("Folder/A"));
            Assert.IsNull(App.GetSessionById("Target/A"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RebuildsKeepOneSubscriptionAndClosingRemovesIt(bool close)
        {
            var visible = Session("Folder/Visible"); var hidden = Session("Folder/Hidden");
            App.ReplaceSessionCatalog(new[] { visible, hidden });
            using (var dock = new DockPanel())
            {
                var view = new SessionTreeview(dock);
                try
                {
                    for (int i = 0; i < 12; i++) Filter(view, i % 2 == 0 ? "Visible" : "");
                    Assert.AreEqual(1, Callbacks(visible, view));
                    Assert.AreEqual(1, Callbacks(hidden, view));
                }
                finally { if (close) view.Close(); else view.Dispose(); }
                Assert.AreEqual(0, Callbacks(visible, view));
                Assert.AreEqual(0, Callbacks(hidden, view));
                Assert.IsNull(visible.OnPropertyChanging);
                App.RemoveSession(visible.SessionId);
                Assert.DoesNotThrow(() => App.AddSession(Session("AfterClose")));
            }
        }

        [Test]
        public void LeafMoveEditAndDeleteKeepCatalogTreeAndSubscriptionsInSync()
        {
            var session = Session("Folder/Server");
            App.ReplaceSessionCatalog(new[] { session, Session("Target/Existing") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                var root = Root(view);
                Assert.IsTrue(view.MoveSessionNode(root.Nodes["Folder"].Nodes["Server"], root.Nodes["Target"]));
                Assert.AreEqual("Target/Server", session.SessionId);
                Assert.IsNull(App.GetSessionById("Folder/Server"));
                var edited = (SessionData)session.Clone();
                edited.SessionId = "Target/Renamed";
                edited.SessionName = "Renamed";
                session.CopyFrom(edited);
                Assert.AreSame(session, App.GetSessionById("target/renamed"));
                Assert.IsNull(App.GetSessionById("Target/Server"));
                Assert.AreSame(session, Root(view).Nodes["Target"].Nodes["Renamed"].Tag);
                Assert.AreEqual(2, App.GetAllSessions().Count);
                Assert.AreEqual(1, Callbacks(session, view));
                App.RemoveSession("target/renamed");
                Assert.IsNull(Root(view).Nodes["Target"].Nodes["Renamed"]);
                Assert.AreEqual(0, Callbacks(session, view));
            }
        }

        [Test]
        public void HiddenSessionNameConflictIsRejectedBeforeEditing()
        {
            App.ReplaceSessionCatalog(new[] { Session("Folder/Visible"), Session("Folder/Hidden") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Filter(view, "Visible");
                var folder = Root(view).Nodes["Folder"];
                object[] args = { folder, folder.Nodes["Visible"], "hidden", null };
                Assert.IsFalse((bool)typeof(SessionTreeview).GetMethod("ValidateSessionNameChange", Private).Invoke(view, args));
                Assert.IsNotEmpty((string)args[3]);
                args = new object[] { folder, folder.Nodes["Visible"], "visible", null };
                Assert.IsTrue((bool)typeof(SessionTreeview).GetMethod("ValidateSessionNameChange", Private).Invoke(view, args));
            }
        }

        [TestCase("", false, false)]
        [TestCase("", false, true)]
        [TestCase("", true, false)]
        [TestCase("", true, true)]
        [TestCase("Folder/", false, false)]
        [TestCase("Folder/", false, true)]
        [TestCase("Folder/", true, false)]
        [TestCase("Folder/", true, true)]
        public void PaddedDuplicateNamesAreRejectedForNewAndEditedSessions(string prefix, bool filtered, bool creating)
        {
            var originalSession = Session(prefix + "Original");
            var taken = Session(prefix + "Taken");
            App.ReplaceSessionCatalog(new[] { originalSession, taken });
            App.SaveSessions();
            string before = File.ReadAllText(Path.Combine(directory, "Sessions.XML"));
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                if (filtered) Filter(view, "Original");
                var parent = prefix.Length == 0 ? Root(view) : Root(view).Nodes["Folder"];
                Assert.IsFalse(ValidateEditorName(view, parent, creating ? null : parent.Nodes["Original"], " \ttAkEn \t"));
                Assert.AreSame(originalSession, App.GetSessionById(prefix + "Original"));
                Assert.AreSame(taken, App.GetSessionById(prefix + "Taken"));
                Assert.AreEqual(2, App.GetAllSessions().Count);
                Assert.AreEqual(before, File.ReadAllText(Path.Combine(directory, "Sessions.XML")));

                // Trimming must still allow keeping the current name and using a unique name.
                Assert.IsTrue(ValidateEditorName(view, parent, parent.Nodes["Original"], " Original "));
                Assert.IsTrue(ValidateEditorName(view, parent, creating ? null : parent.Nodes["Original"], " New Name "));
            }
        }

        [TestCase("", false)]
        [TestCase("", true)]
        [TestCase("Folder/", false)]
        [TestCase("Folder/", true)]
        public void PropertyGridValidationChecksTheUntrimmedNameItStores(string prefix, bool filtered)
        {
            var originalSession = Session(prefix + "Original");
            var taken = Session(prefix + " Taken ");
            App.ReplaceSessionCatalog(new[] { originalSession, taken });
            App.SaveSessions();
            string file = Path.Combine(directory, "Sessions.XML");
            string before = File.ReadAllText(file);
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                if (filtered) Filter(view, "Original");
                var parent = prefix.Length == 0 ? Root(view) : Root(view).Nodes["Folder"];
                var node = parent.Nodes["Original"];
                object[] args = { parent, node, " Taken ", null };
                Assert.IsFalse((bool)typeof(SessionTreeview).GetMethod("ValidateSessionNameChange", Private).Invoke(view, args));
                Assert.IsNotEmpty((string)args[3]);
                Assert.AreSame(originalSession, App.GetSessionById(prefix + "Original"));
                Assert.AreSame(taken, App.GetSessionById(prefix + " Taken "));
                Assert.AreEqual(before, File.ReadAllText(file));

                // A distinct padded name is supported by the property grid and must round-trip.
                originalSession.SessionName = " Unique ";
                originalSession.SessionId = prefix + originalSession.SessionName;
                App.SaveSessions();
                App.ReplaceSessionCatalog(SessionData.LoadSessionsFromFile(file));
                Assert.AreEqual(2, App.GetAllSessions().Count);
                Assert.AreEqual(" Unique ", App.GetSessionById(prefix + " Unique ").SessionName);
                Assert.AreEqual(" Taken ", App.GetSessionById(prefix + " Taken ").SessionName);
            }
        }

        [TestCase(false, false, "Folder/Renamed")]
        [TestCase(false, true, "Folder/Renamed")]
        [TestCase(true, false, "Folder/New")]
        [TestCase(true, true, "Folder/New")]
        [TestCase(false, false, "Folder/Original")]
        [TestCase(false, true, "Folder/Original")]
        [TestCase(true, false, "New")]
        [TestCase(true, true, "New")]
        public void SessionSavesPreserveEmptyFoldersAndTheirExpansionEvenOnFailure(bool creating, bool fail, string targetId)
        {
            var originalSession = Session("Folder/Original");
            App.AddSession(originalSession);
            App.SaveSessions();
            string file = Path.Combine(directory, "Sessions.XML");
            string before = File.ReadAllText(file);
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                var root = Root(view);
                root.Nodes["Folder"].Nodes.Add("EmptySibling", "EmptySibling");
                root.Nodes.Add("EmptyParent", "EmptyParent").Nodes.Add("EmptyChild", "EmptyChild");
                var tree = (TreeView)typeof(SessionTreeview).GetField("treeView1", Private).GetValue(view);
                var handle = tree.Handle;
                root.ExpandAll();
                tree.SelectedNode = root.Nodes["EmptyParent"].Nodes["EmptyChild"];

                var edited = Session(targetId);
                edited.Host = "changed.invalid";
                var saved = creating ? edited : originalSession;
                using (var locked = fail ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                {
                    if (fail) Assert.Throws<IOException>(() => App.SaveSessionChanges(saved, edited, App.SaveSessions));
                    else App.SaveSessionChanges(saved, edited, App.SaveSessions);
                }

                root = Root(view);
                Assert.IsNotNull(root.Nodes["Folder"].Nodes["EmptySibling"]);
                Assert.IsNotNull(root.Nodes["EmptyParent"].Nodes["EmptyChild"]);
                Assert.IsTrue(root.Nodes["EmptyParent"].IsExpanded);
                Assert.AreSame(root.Nodes["EmptyParent"].Nodes["EmptyChild"], tree.SelectedNode);
                if (fail)
                {
                    Assert.AreEqual(before, File.ReadAllText(file));
                    Assert.AreSame(originalSession, App.GetSessionById("Folder/Original"));
                    Assert.AreEqual(1, App.GetAllSessions().Count);
                }
                else
                {
                    Assert.AreSame(saved, App.GetSessionById(edited.SessionId));
                    Assert.AreEqual(creating ? 2 : 1, App.GetAllSessions().Count);
                    Assert.AreEqual("changed.invalid", SessionData.LoadSessionsFromFile(file)
                        .Single(s => s.SessionId == edited.SessionId).Host);
                }
            }
        }

        [TestCase("delete")]
        [TestCase("move")]
        [TestCase("replace")]
        public void NonSaveCatalogResetsDoNotRestoreRemovedFolders(string operation)
        {
            var session = Session("Folder/Original");
            App.ReplaceSessionCatalog(new[] { session, Session("Target/Anchor") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Root(view).Nodes["Folder"].Nodes.Add("Empty", "Empty").Nodes.Add("Child", "Child");
                App.SaveSessionChanges(session, (SessionData)session.Clone(), App.SaveSessions);
                Assert.IsNotNull(Root(view).Nodes["Folder"].Nodes["Empty"].Nodes["Child"]);

                if (operation == "delete") App.RemoveSessionFolder("Folder");
                else if (operation == "move") App.MoveSessionFolder("Folder", "Moved");
                else App.ReplaceSessionCatalog(new[] { Session("Replacement") });

                Assert.IsNull(Root(view).Nodes["Folder"]);
                if (operation == "move") Assert.IsNotNull(Root(view).Nodes["Moved"].Nodes["Original"]);
                if (operation == "replace") Assert.IsNotNull(Root(view).Nodes["Replacement"]);
            }
        }

        [Test]
        public void SaveDoesNotRestoreEmptyFoldersOverANewSessionAtTheSamePath()
        {
            App.AddSession(Session("Original"));
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Root(view).Nodes.Add("Vacant", "Vacant").Nodes.Add("Child", "Child");
                var session = Session("Vacant");
                App.SaveSessionChanges(session, session, App.SaveSessions);

                Assert.AreSame(session, Root(view).Nodes["Vacant"].Tag);
                Assert.AreEqual(0, Root(view).Nodes["Vacant"].Nodes.Count);
                Assert.AreSame(session, App.GetSessionById("Vacant"));
            }
        }

        [Test]
        public void EditorValidatesTheSameTrimmedNameThatItSaves()
        {
            var session = Session("Original");
            using (var icons = new ImageList())
            using (var editor = new dlgEditSession(session, icons))
            {
                var name = (TextBox)typeof(dlgEditSession).GetField("textBoxSessionName", Private).GetValue(editor);
                name.Text = " \tTaken \t";
                string validated = null;
                editor.SessionNameValidator = delegate(string value, out string error)
                {
                    validated = value;
                    error = "Duplicate name";
                    return false;
                };
                var args = new System.ComponentModel.CancelEventArgs();
                typeof(dlgEditSession).GetMethod("textBoxSessionName_Validating", Private)
                    .Invoke(editor, new object[] { name, args });
                Assert.AreEqual("Taken", validated);
                Assert.IsTrue(args.Cancel);
                Assert.AreEqual("Original", session.SessionName);
            }
        }

        [Test]
        public void FolderMoveAndCaseOnlyRenamePreserveExpandedDescendants()
        {
            App.ReplaceSessionCatalog(new[] { Session("Folder/Nested/Server"), Session("Target/Existing"), Session("Other/Keep") });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                var tree = (TreeView)typeof(SessionTreeview).GetField("treeView1", Private).GetValue(view);
                var handle = tree.Handle;
                Root(view).ExpandAll();
                Assert.IsTrue(Root(view).Nodes["Folder"].Nodes["Nested"].IsExpanded);
                Assert.IsTrue(view.MoveSessionNode(Root(view).Nodes["Folder"], Root(view).Nodes["Target"]));
                Assert.IsTrue(Root(view).Nodes["Target"].Nodes["Folder"].Nodes["Nested"].IsExpanded);
                Assert.IsTrue(Root(view).Nodes["Other"].IsExpanded);
                view.RenameFolderNode(Root(view).Nodes["Target"].Nodes["Folder"], "folder");
                Assert.AreEqual("Target/folder/Nested/Server", App.GetSessionById("Target/folder/Nested/Server").SessionId);
                Assert.IsTrue(Root(view).Nodes["Target"].Nodes["folder"].Nodes["Nested"].IsExpanded);
            }
        }

        [Test]
        public void LegacyMovedFolderHelperAlsoUpdatesHiddenCatalogEntries()
        {
            var visible = Session("Folder/Visible"); var hidden = Session("Folder/Hidden");
            App.ReplaceSessionCatalog(new[] { visible, hidden });
            using (var dock = new DockPanel())
            using (var view = new SessionTreeview(dock))
            {
                Filter(view, "Visible"); var root = Root(view); var folder = root.Nodes["Folder"];
                var target = root.Nodes.Add("Target", "Target"); folder.Remove(); target.Nodes.Add(folder);
                view.resetFoldersChildrenPaths(folder);
                Assert.AreEqual("Target/Folder/Hidden", hidden.SessionId);
            }
        }
    }
}
