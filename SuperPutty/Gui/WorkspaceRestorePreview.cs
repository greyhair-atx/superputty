using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using SuperPutty.Data;

namespace SuperPutty.Gui
{
    internal sealed class WorkspaceRestorePreview : Form
    {
        private static readonly string[] Resolutions = { "Keep Current", "Use Backup", "Keep Both" };
        private readonly CheckBox mergeSessions;
        internal bool IsMergingSessions => mergeSessions.Checked;

        internal WorkspaceRestorePreview(string archivePath, WorkspaceBackup.RestorePlan plan)
        {
            Text = "Preview Workspace Restore";
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(770, 540);
            MinimumSize = new Size(580, 440);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var summary = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                Text = "Backup: " + Path.GetFileName(archivePath) + "\r\nWorkspace: " + plan.Folder,
                Margin = new Padding(3, 0, 3, 8)
            };
            layout.Controls.Add(summary, 0, 0);

            var merge = plan.SessionMerge;
            mergeSessions = new CheckBox
            {
                Text = "Merge Sessions Only", AutoSize = true,
                Visible = merge != null || plan.MergeUnavailable != null, Enabled = merge != null,
                Margin = new Padding(3, 0, 3, 7)
            };
            layout.Controls.Add(mergeSessions, 0, 1);

            var changes = new ListView
            {
                AccessibleName = "Workspace file changes", View = View.Details, Dock = DockStyle.Fill,
                FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            changes.Columns.Add("Action", 110);
            changes.Columns.Add("Workspace file", 550);
            var filePreview = new Panel { Dock = DockStyle.Fill };
            filePreview.Controls.Add(changes);
            layout.Controls.Add(filePreview, 0, 2);

            var details = new TextBox
            {
                AccessibleName = "Session changes and paths to check", Dock = DockStyle.Fill,
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Margin = new Padding(3, 7, 3, 7)
            };
            layout.Controls.Add(details, 0, 3);

            var confirmation = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill
            };
            layout.Controls.Add(confirmation, 0, 4);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill,
                WrapContents = false, Padding = new Padding(0, 7, 0, 0)
            };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var restore = new Button { DialogResult = DialogResult.OK, AutoSize = true };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(restore);
            layout.Controls.Add(buttons, 0, 5);

            DataGridView conflicts = null;
            void UpdatePreview()
            {
                bool merging = IsMergingSessions;
                bool showConflicts = merging && conflicts != null;
                changes.Visible = !showConflicts;
                if (conflicts != null) conflicts.Visible = showConflicts;
                changes.Items.Clear();
                if (merging)
                    changes.Items.Add(new ListViewItem(new[] { merge.HasChanges ? "Merge" : "No change", "Sessions.XML" }));
                else
                {
                    foreach (var change in plan.Changes.Where(change => !plan.LayoutProblems.ContainsKey(change.Name)))
                        changes.Items.Add(new ListViewItem(new[] { change.Action, change.Name }));
                    foreach (var problem in plan.LayoutProblems)
                        changes.Items.Add(new ListViewItem(new[] { "Unavailable", problem.Key }));
                }

                string text = merging ? MergeDetails(merge) : plan.Details;
                if (!merging && !plan.CanRestoreWorkspace)
                    text += "Layout problems\n" + String.Join("\n", plan.LayoutProblems.Select(problem => "  " + problem.Key + " — " + problem.Value)) + "\n";
                details.Text = text.Length == 0 ? "No session details or path notices for this backup." :
                    text.Replace("\r\n", "\n").Replace("\n", "\r\n");
                restore.Text = merging ? "Merge and Close" : "Restore and Close";
                restore.Enabled = merging ? merge.HasChanges && merge.FitsCatalog : plan.CanRestoreWorkspace && plan.HasChanges;
                confirmation.Text = merging ? MergeConfirmation(merge) : RestoreConfirmation(plan);
            }

            if (merge?.Conflicts.Count > 0)
            {
                conflicts = CreateConflictGrid(merge, UpdatePreview);
                filePreview.Controls.Add(conflicts);
                restore.Click += (sender, args) => { if (IsMergingSessions) conflicts.EndEdit(); };
            }
            mergeSessions.CheckedChanged += (sender, args) => UpdatePreview();
            UpdatePreview();
            layout.SizeChanged += (sender, args) =>
            {
                int textWidth = Math.Max(0, layout.ClientSize.Width - layout.Padding.Horizontal - summary.Margin.Horizontal);
                summary.MaximumSize = confirmation.MaximumSize = new Size(textWidth, 0);
            };
            CancelButton = cancel;
            ActiveControl = cancel;
            ThemeManager.Apply(this);
        }

        private static DataGridView CreateConflictGrid(WorkspaceSessionMerge merge, Action updatePreview)
        {
            var grid = new DataGridView
            {
                Name = "sessionMergeConflicts", AccessibleName = "Session merge conflicts", Dock = DockStyle.Fill,
                VirtualMode = true, RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Session path", ReadOnly = true, FillWeight = 31 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Changed fields", ReadOnly = true, FillWeight = 26 });
            var choice = new DataGridViewComboBoxColumn { HeaderText = "Resolution", MinimumWidth = 105, FillWeight = 17 };
            choice.Items.AddRange(Resolutions);
            grid.Columns.Add(choice);
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Keep Both copy path", ReadOnly = true, FillWeight = 26 });
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.RowCount = merge.Conflicts.Count;
            grid.CellValueNeeded += (sender, args) =>
            {
                var conflict = merge.Conflicts[args.RowIndex];
                switch (args.ColumnIndex)
                {
                    case 0: args.Value = conflict.SessionPath; break;
                    case 1: args.Value = conflict.ChangedFields; break;
                    case 2: args.Value = Resolutions[(int)conflict.Choice]; break;
                    case 3: args.Value = conflict.CopyPath; break;
                }
            };
            grid.CurrentCellDirtyStateChanged += (sender, args) =>
            {
                if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValuePushed += (sender, args) =>
            {
                int resolution = Array.IndexOf(Resolutions, args.Value as string);
                if (args.ColumnIndex != 2 || resolution < 0) return;
                merge.Conflicts[args.RowIndex].Choice = (WorkspaceSessionMerge.Resolution)resolution;
                updatePreview();
            };
            grid.CellToolTipTextNeeded += (sender, args) =>
            {
                if (args.RowIndex >= 0 && args.ColumnIndex >= 0)
                    args.ToolTipText = Convert.ToString(grid[args.ColumnIndex, args.RowIndex].Value);
            };
            return grid;
        }

        private static string MergeDetails(WorkspaceSessionMerge merge)
        {
            var result = new StringBuilder();
            var added = merge.Additions.Select(addition => String.Equals(addition.Backup.SessionId, addition.Destination, StringComparison.Ordinal)
                ? addition.Destination : addition.Backup.SessionId + " → " + addition.Destination);
            WorkspaceBackup.DescribeList(result, "Sessions added", added.Concat(merge.Conflicts
                .Where(conflict => conflict.Choice == WorkspaceSessionMerge.Resolution.KeepBoth).Select(conflict => conflict.CopyPath)), always: true);
            WorkspaceBackup.DescribeList(result, "Sessions updated", merge.Conflicts
                .Where(conflict => conflict.Choice == WorkspaceSessionMerge.Resolution.UseBackup).Select(conflict => conflict.SessionPath), always: true);
            WorkspaceBackup.DescribeList(result, "Paths to check", merge.SelectedKeyNotices());
            return result.ToString();
        }

        private static string MergeConfirmation(WorkspaceSessionMerge merge)
        {
            if (!merge.FitsCatalog) return "The merge exceeds the supported number of sessions. Review the resolutions.";
            if (!merge.HasChanges) return "The current merge selections make no session changes.";
            return "Merge saves a recovery archive and closes SuperPuTTY and its open sessions. Reopen SuperPuTTY to load the merged catalog.";
        }

        private static string RestoreConfirmation(WorkspaceBackup.RestorePlan plan)
        {
            string message;
            if (!plan.CanRestoreWorkspace)
                message = plan.SessionMerge == null ? "The listed layout errors block full workspace restore."
                    : "The listed layout errors block full workspace restore. Select Merge Sessions Only to recover sessions.";
            else if (plan.HasChanges)
                message = "Restore saves a recovery archive and closes SuperPuTTY and its open sessions. Reopen SuperPuTTY to use the restored workspace. Only restore backups you trust.";
            else
                message = "The files in this backup already match the current workspace.";
            return plan.MergeUnavailable == null ? message : message + " " + plan.MergeUnavailable;
        }
    }
}
