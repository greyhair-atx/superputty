using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using NUnit.Framework;
using SuperPutty;
using SuperPutty.Data;
using SuperPutty.Gui.Docking;
using WeifenLuo.WinFormsUI.Docking;
using App = SuperPutty.SuperPuTTY;

namespace SuperPuttyUnitTests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class SessionTabActionsTests
    {
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void LayoutChangeChecksApprovalAndPendingSavesBeforeClosingAnyTabs(bool approve, bool saved)
        {
            using (var host = new Form())
            using (var theme = new OutlinedVS2015LightTheme())
            using (var dock = new DockPanel { Theme = theme })
            using (var first = new TestPanel(SessionConnectionState.Connected))
            using (var second = new TestPanel(SessionConnectionState.Disconnected))
            {
                host.Controls.Add(dock);
                first.Show(dock, DockState.Document);
                second.Show(dock, DockState.Document);
                _ = first.Handle;
                _ = second.Handle;
                int confirmationCount = 0, prepareCount = 0;
                int closingCount = 0, closedCount = 0;
                first.FormClosing += (sender, args) =>
                {
                    Assert.AreSame(dock, second.DockPanel);
                    closingCount++;
                };
                second.FormClosing += (sender, args) =>
                {
                    Assert.AreSame(dock, first.DockPanel);
                    closingCount++;
                };
                first.FormClosed += (sender, args) => closedCount++;
                second.FormClosed += (sender, args) => closedCount++;

                bool closed = frmSuperPutty.TryCloseLayoutContents(dock, count =>
                {
                    confirmationCount++;
                    Assert.AreEqual(1, count);
                    Assert.AreSame(dock, first.DockPanel);
                    Assert.AreSame(dock, second.DockPanel);
                    return approve;
                }, () => { prepareCount++; return saved; });

                Assert.AreEqual(approve && saved, closed);
                Assert.AreEqual(1, confirmationCount);
                Assert.AreEqual(approve ? 1 : 0, prepareCount);
                Assert.AreEqual(0, first.PromptCount, "Layout confirmation must replace per-tab prompts.");
                Assert.AreEqual(closed ? 2 : 0, closingCount);
                Assert.AreEqual(closed ? 2 : 0, closedCount);
                if (closed) Assert.AreEqual(0, dock.Contents.Count);
                else
                {
                    Assert.AreSame(dock, first.DockPanel);
                    Assert.AreSame(dock, second.DockPanel);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALayoutCloseVetoLeavesEveryWindowAttachedAndAllowsRetry(bool legacyCloseHandler)
        {
            using (var host = new Form())
            using (var theme = new OutlinedVS2015LightTheme())
            using (var dock = new DockPanel { Theme = theme })
            using (var terminal = new TestPanel(SessionConnectionState.Connected))
            using (var tool = new ToolWindow())
            {
                host.Controls.Add(dock);
                terminal.Show(dock, DockState.Document);
                tool.Show(dock, DockState.DockRight);
                _ = terminal.Handle;
                _ = tool.Handle;
                bool cancel = true;
                int closeChecks = 0;
                int closedTabs = 0;
                terminal.FormClosing += (sender, args) => closeChecks++;
                terminal.FormClosed += (sender, args) => closedTabs++;
                if (legacyCloseHandler) tool.Closing += (sender, args) => args.Cancel = cancel;
                else tool.FormClosing += (sender, args) => args.Cancel = cancel;

                Assert.False(frmSuperPutty.TryCloseLayoutContents(dock, count => true, () => true));

                Assert.AreEqual(1, closeChecks);
                Assert.AreEqual(0, closedTabs);
                Assert.False(terminal.IsDisposed);
                Assert.AreSame(dock, terminal.DockPanel);
                Assert.AreSame(dock, tool.DockPanel);

                cancel = false;
                Assert.True(frmSuperPutty.TryCloseLayoutContents(dock, count => true, () => true));
                Assert.AreEqual(2, closeChecks);
                Assert.AreEqual(1, closedTabs);
                Assert.AreEqual(0, dock.Contents.Count);
            }
        }

        [Test]
        public void ASessionOpenedByACloseHandlerKeepsTheCurrentWorkspaceOpen()
        {
            using (var host = new Form())
            using (var theme = new OutlinedVS2015LightTheme())
            using (var dock = new DockPanel { Theme = theme })
            using (var existing = new TestPanel(SessionConnectionState.Connected))
            using (var added = new TestPanel(SessionConnectionState.Connected))
            {
                host.Controls.Add(dock);
                existing.Show(dock, DockState.Document);
                existing.FormClosing += (sender, args) => added.Show(dock, DockState.Document);

                Assert.False(frmSuperPutty.TryCloseLayoutContents(dock, count => true, () => true));
                Assert.AreSame(dock, existing.DockPanel);
                Assert.AreSame(dock, added.DockPanel);
                Assert.AreEqual(2, dock.Contents.Count);
            }
        }

        [Test, NonParallelizable]
        public void AWindowRequestedAfterClosingStartsOpensInTheNewLayout()
        {
            using (var host = new Form())
            using (var theme = new OutlinedVS2015LightTheme())
            using (var dock = new DockPanel { Theme = theme })
            using (var first = new TestPanel(SessionConnectionState.Connected))
            using (var second = new TestPanel(SessionConnectionState.Connected))
            using (var restored = new ToolWindow())
            using (var requested = new ToolWindow())
            {
                host.Controls.Add(dock);
                first.Show(dock, DockState.Document);
                second.Show(dock, DockState.Document);
                _ = first.Handle;
                _ = second.Handle;
                first.FormClosed += (sender, args) =>
                {
                    requested.Show(dock, DockState.Document);
                    Assert.That(requested.DockPanel, Is.Null);
                };

                var original = App.CurrentLayout;
                var replacement = new LayoutData(Path.Combine(Path.GetTempPath(), "Replacement.xml"));
                EventHandler<LayoutChangedEventArgs> change = (sender, args) =>
                {
                    args.Cancel = !frmSuperPutty.TryCloseLayoutContents(dock, count => count == 2, () => true);
                    Assert.That(dock.Contents.Count, Is.Zero);
                    restored.Show(dock, DockState.DockRight);
                };
                App.LayoutChanging += change;
                try
                {
                    App.LoadLayout(replacement);
                    Assert.That(App.CurrentLayout, Is.SameAs(replacement));
                    Assert.That(first.IsDisposed && second.IsDisposed, Is.True);
                    Assert.That(restored.DockPanel, Is.SameAs(dock));
                    Assert.That(requested.DockPanel, Is.SameAs(dock));
                }
                finally
                {
                    App.LayoutChanging -= change;
                    App.LoadLayout(original, true);
                }
            }
        }

        [TestCase(SessionConnectionState.Connected, false, true)]
        [TestCase(SessionConnectionState.Connecting, false, true)]
        [TestCase(SessionConnectionState.Reconnecting, false, true)]
        [TestCase(SessionConnectionState.Unknown, false, true)]
        [TestCase(SessionConnectionState.Connected, true, false)]
        [TestCase(SessionConnectionState.Connecting, true, false)]
        [TestCase(SessionConnectionState.Reconnecting, true, false)]
        [TestCase(SessionConnectionState.Unknown, true, false)]
        [TestCase(SessionConnectionState.Disconnected, false, false)]
        public void CloseUsesConnectionStateRatherThanWindowPresence(SessionConnectionState state, bool approve, bool cancelled)
        {
            using (var panel = new TestPanel(state))
            {
                panel.Approve = approve;
                Assert.AreEqual(cancelled, panel.RequestClose(CloseReason.UserClosing));
                Assert.AreEqual(state == SessionConnectionState.Disconnected ? 0 : 1, panel.PromptCount);
            }
        }

        [Test]
        public void CloseQuestionContainsOnlyTheTabName()
        {
            Assert.AreEqual("Close tab 'server'?", ctlPuttyPanel.GetCloseConfirmationMessage("server"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GuiLoadsMiddleClickPreferenceAndDoesNotApplyAnUnsavedChange(bool enabled)
        {
            bool original = SuperPutty.SuperPuTTY.Settings.MiddleClickClosesWithoutConfirmation;
            string originalFolder = SuperPutty.SuperPuTTY.Settings.SettingsFolder;
            string directory = Path.Combine(Path.GetTempPath(), "SuperPutty-OptionsTest-" + Guid.NewGuid());
            Directory.CreateDirectory(directory);
            try
            {
                SuperPutty.SuperPuTTY.Settings.SettingsFolder = directory;
                SuperPutty.SuperPuTTY.Settings.MiddleClickClosesWithoutConfirmation = enabled;
                using (var options = new dlgFindPutty(guiOnly: true))
                {
                    var checkbox = (CheckBox)options.Controls.Find("checkMiddleClickClose", true).Single();
                    Assert.AreEqual(enabled, checkbox.Checked);
                    Assert.AreEqual("Tabs and Docking", checkbox.Parent.Text);
                    Assert.IsTrue(checkbox.Parent.ClientRectangle.Contains(checkbox.Bounds));
                    checkbox.Checked = !enabled;
                    Assert.AreEqual(enabled, SuperPutty.SuperPuTTY.Settings.MiddleClickClosesWithoutConfirmation);
                }
            }
            finally
            {
                SuperPutty.SuperPuTTY.Settings.MiddleClickClosesWithoutConfirmation = original;
                SuperPutty.SuperPuTTY.Settings.SettingsFolder = originalFolder;
                Directory.Delete(directory, true);
            }
        }

        [TestCase(false, true)]
        [TestCase(true, false)]
        public void ActiveTabHonorsCloseConfirmation(bool approve, bool cancelled)
        {
            using (TestPanel panel = new TestPanel(true))
            {
                panel.Approve = approve;
                Assert.AreEqual(cancelled, panel.RequestClose(CloseReason.UserClosing));
                Assert.AreEqual(1, panel.PromptCount);
            }
        }

        [Test]
        public void InactiveTabAndOwnerShutdownDoNotPrompt()
        {
            using (TestPanel panel = new TestPanel(false))
            {
                Assert.IsFalse(panel.RequestClose(CloseReason.UserClosing));
                Assert.AreEqual(0, panel.PromptCount);
            }
            using (TestPanel panel = new TestPanel(true))
            {
                Assert.IsFalse(panel.RequestClose(CloseReason.FormOwnerClosing));
                Assert.AreEqual(0, panel.PromptCount);
            }
        }

        [Test]
        public void AutomaticOrAlreadyConfirmedCloseDoesNotPrompt()
        {
            using (TestPanel panel = new TestPanel(true))
            {
                IntPtr handle = panel.Handle;
                panel.CloseWithoutConfirmation();
                Assert.AreEqual(0, panel.PromptCount);
                Assert.IsTrue(panel.IsDisposed);
            }
        }

        [Test]
        public void RestartShortcutCanBeConfiguredAndLoaded()
        {
            var settings = SuperPutty.SuperPuTTY.Settings;
            Keys original = settings.Action_RestartSession_Shortcut;
            try
            {
                settings.UpdateFromShortcuts(new[] { new KeyboardShortcut
                {
                    Name = "RestartSession", Key = Keys.R, Modifiers = Keys.Control | Keys.Shift
                }});
                KeyboardShortcut shortcut = settings.LoadShortcuts().Single(s => s.Name == "RestartSession");
                Assert.AreEqual(Keys.R, shortcut.Key);
                Assert.AreEqual(Keys.Control | Keys.Shift, shortcut.Modifiers);
            }
            finally { settings.Action_RestartSession_Shortcut = original; }
        }

        [TestCase(ConnectionProtocol.SSH, true)]
        [TestCase(ConnectionProtocol.Telnet, true)]
        [TestCase(ConnectionProtocol.VNC, false)]
        [TestCase(ConnectionProtocol.RDP, false)]
        [TestCase(ConnectionProtocol.PS, false)]
        [TestCase(ConnectionProtocol.WINCMD, false)]
        [TestCase(ConnectionProtocol.Mintty, false)]
        public void RestartCommandIsLimitedToPuttyClients(ConnectionProtocol protocol, bool expected)
        {
            Assert.AreEqual(expected, ctlPuttyPanel.SupportsPuttyRestart(protocol));
        }

        private sealed class TestPanel : ctlPuttyPanel
        {
            public bool Approve;
            public int PromptCount;

            public TestPanel(bool active)
                : base(new SessionData { Proto = ConnectionProtocol.SSH, Host = "test", SessionName = "Test" }, null)
            {
                AppPanel.ApplicationName = String.Empty;
                if (active)
                    typeof(ApplicationPanel).GetField("m_Process", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(AppPanel, Process.GetCurrentProcess());
            }

            public TestPanel(SessionConnectionState state) : this(false)
            {
                var original = AppPanel;
                Controls.Remove(original);
                original.Dispose();
                var replacement = new StatePanel(state);
                typeof(ctlPuttyPanel).GetProperty("AppPanel").SetValue(this, replacement, null);
                Controls.Add(replacement);
            }

            protected override bool ConfirmSessionClose()
            {
                PromptCount++;
                return Approve;
            }

            public bool RequestClose(CloseReason reason)
            {
                var args = new FormClosingEventArgs(reason, false);
                OnFormClosing(args);
                return args.Cancel;
            }
        }

        private sealed class StatePanel : ApplicationPanel
        {
            private readonly SessionConnectionState state;
            internal StatePanel(SessionConnectionState state) : base(ConnectionProtocol.SSH) { this.state = state; }
            public override bool ExternalProcessCaptured { get { return true; } }
            public override SessionConnectionState ConnectionState { get { return state; } }
        }
    }
}
