using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using SuperPutty.Data;
using SuperPutty.Gui;
using SuperPutty.Utils;

namespace SuperPutty
{
    public partial class frmSuperPutty
    {
        private const string WorkspaceBackupFilter = "SuperPuTTY workspace backup (*.spbackup)|*.spbackup";
        private WorkspaceBackup.RestorePlan pendingWorkspaceRestore;
        private Task workspaceRestoreTask;
        private string workspaceRecoveryPath;
        private bool workspaceOperationInProgress;

        private bool WorkspaceFileOperationAvailable => pendingWorkspaceRestore == null && WorkspaceFileOperationIdle;

        private bool WorkspaceFileOperationIdle => !workspaceOperationInProgress && sessionLoadCancellation == null &&
            !SuperPuTTY.IsSessionWriteInProgress && !SuperPuTTY.IsLayoutTransitionInProgress;

        private bool ShouldSaveWorkspaceOnClose => workspaceRecoveryPath == null || pendingWorkspaceRestore?.ChangesOnlySessions == true;

        private async void backUpWorkspaceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!WorkspaceFileOperationAvailable || !SuperPuTTY.IsSessionCatalogReady) return;
            using (var dialog = new SaveFileDialog
            {
                Title = "Back Up Workspace", Filter = WorkspaceBackupFilter, DefaultExt = "spbackup",
                InitialDirectory = SuperPuTTY.Settings.SettingsFolder, RestoreDirectory = true,
                FileName = "SuperPuTTY Workspace " + DateTime.Today.ToString("yyyy-MM-dd") + ".spbackup"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || !WorkspaceFileOperationAvailable) return;
                workspaceOperationInProgress = true;
                try
                {
                    string folder = SuperPuTTY.Settings.SettingsFolder;
                    string preferences = SuperPuTTY.Settings.SettingsFilePath;
                    var provider = SuperPuTTY.Settings.Providers.OfType<PortableSettingsProvider>().Single();
                    var settings = provider.CreateWorkspaceSnapshot(SuperPuTTY.Settings);
                    byte[] preferenceSnapshot = EncodeWorkspaceFile(stream => settings.Save(stream));
                    byte[] autoLayout = EncodeWorkspaceFile(stream => DockPanel.SaveAsXml(stream, Encoding.UTF8));
                    foreach (var document in DockPanel.Contents.OfType<ToolWindowDocument>()) RememberSessionDocking(document);
                    byte[] docking = SessionDocking.CreateSnapshot(folder);
                    var sessions = SuperPuTTY.GetAllSessions().Select(session => session.CreateSnapshot()).ToList();
                    await Task.Run(() => WorkspaceBackup.Create(dialog.FileName, folder, preferences, preferenceSnapshot,
                        EncodeWorkspaceFile(stream => SessionStorage.WriteCatalog(stream, sessions)), autoLayout, docking));
                    if (!IsDisposed && !IsShuttingDown) SuperPuTTY.ReportStatus("Workspace backup saved to {0}", dialog.FileName);
                }
                catch (Exception ex) when (WorkspaceBackup.IsWorkspaceError(ex)) { ShowWorkspaceError("Unable to Back Up Workspace", ex); }
                finally { workspaceOperationInProgress = false; }
            }
        }

        private async void restoreWorkspaceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!WorkspaceFileOperationAvailable) return;
            using (var dialog = new OpenFileDialog
            {
                Title = "Open Workspace Backup", Filter = WorkspaceBackupFilter,
                InitialDirectory = SuperPuTTY.Settings.SettingsFolder, RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) await PreviewWorkspaceRestoreAsync(dialog.FileName);
            }
        }

        private async Task PreviewWorkspaceRestoreAsync(string archivePath)
        {
            if (!WorkspaceFileOperationAvailable) return;
            WorkspaceBackup.RestorePlan plan;
            workspaceOperationInProgress = true;
            try
            {
                string folder = SuperPuTTY.Settings.SettingsFolder;
                string preferences = SuperPuTTY.Settings.SettingsFilePath;
                plan = await Task.Run(() => WorkspaceBackup.Preview(archivePath, folder, preferences));
                if (IsDisposed || IsShuttingDown) return;
                plan.ValidateLayouts(ValidateDockLayout);
                bool merge;
                using (var preview = new WorkspaceRestorePreview(archivePath, plan))
                {
                    if (preview.ShowDialog(this) != DialogResult.OK) return;
                    merge = preview.IsMergingSessions;
                }
                if (merge) plan = await Task.Run(plan.BuildSessionMergePlan);
            }
            catch (Exception ex) when (WorkspaceBackup.IsWorkspaceError(ex))
            {
                ShowWorkspaceError("Unable to Preview Workspace Restore", ex);
                return;
            }
            finally { workspaceOperationInProgress = false; }

            if (IsDisposed || IsShuttingDown || !plan.HasChanges) return;
            pendingWorkspaceRestore = plan;
            try
            {
                Close();
                if (workspaceRestoreTask != null) await workspaceRestoreTask;
            }
            finally
            {
                pendingWorkspaceRestore = null;
                workspaceRestoreTask = null;
            }
        }

        private async Task RestoreWorkspaceAndCloseAsync(WorkspaceBackup.RestorePlan plan)
        {
            // Return from the first FormClosing event before starting the restore or closing again.
            await Task.Yield();
            bool wasEnabled = Enabled;
            try
            {
                if (!WorkspaceFileOperationIdle || SuperPuTTY.HasPendingSessionMoves)
                    throw new InvalidOperationException("Wait for the current workspace operation or session save to finish, then open the backup again.");
                if (!SettingsFolderResolver.PathsEqual(plan.Folder, SuperPuTTY.Settings.SettingsFolder) ||
                    !SettingsFolderResolver.PathsEqual(plan.PreferencesPath, SuperPuTTY.Settings.SettingsFilePath))
                    throw new InvalidOperationException("The active workspace changed. Open the backup again to preview the current workspace.");

                Enabled = false;
                SuperPuTTY.ReportStatus("Restoring workspace…");
                workspaceRecoveryPath = await Task.Run(() => WorkspaceBackup.Restore(plan));
            }
            catch (Exception ex) when (WorkspaceBackup.IsWorkspaceError(ex))
            {
                Enabled = wasEnabled;
                ShowWorkspaceError("Unable to Restore Workspace", ex);
            }
            finally
            {
                if (workspaceRecoveryPath == null) SingleInstanceHelper.ResumeReceiving();
            }

            if (workspaceRecoveryPath != null && !IsDisposed) Close();
        }

        private void ShowWorkspaceError(string title, Exception error)
        {
            Log.Warn(title, error);
            if (!IsDisposed && !IsShuttingDown)
                MessageBox.Show(this, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static byte[] EncodeWorkspaceFile(Action<Stream> write)
        {
            using (var stream = new MemoryStream())
            {
                write(stream);
                return stream.ToArray();
            }
        }
    }
}
