using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Configuration;
using System.Windows.Forms;
using SuperPutty.Data;
using SuperPutty.Gui;

namespace SuperPutty
{
    public partial class LayoutsList : ToolWindow
    {
        public LayoutsList()
        {
            InitializeComponent();

            this.listBoxLayouts.DataSource = SuperPuTTY.Layouts;
        }

        protected override void OnClosed(EventArgs e)
        {
            this.listBoxLayouts.DataSource = null;
            base.OnClosed(e);
        }

        private void contextMenuStrip_Opening(object sender, CancelEventArgs e)
        {
            var layout = this.listBoxLayouts.SelectedItem as LayoutData;
            e.Cancel = layout == null;

            if (e.Cancel)
                return;
            
            loadInNewInstanceToolStripMenuItem.Enabled = !SuperPuTTY.Settings.SingleInstanceMode;
            renameToolStripMenuItem.Enabled = !layout.IsReadOnly;
            deleteToolStripMenuItem.Enabled = !layout.IsReadOnly;
        }

        private void listBoxLayouts_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                // select item under mouse
                this.listBoxLayouts.SelectedIndex = this.listBoxLayouts.IndexFromPoint(e.X, e.Y);
            }
        }

        private void loadToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LayoutData layout = (LayoutData) this.listBoxLayouts.SelectedItem;
            if (layout != null)
            {
                SuperPuTTY.LoadLayout(layout);
            }
        }

        private void loadInNewInstanceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LayoutData layout = (LayoutData)this.listBoxLayouts.SelectedItem;
            if (layout != null)
            {
                SuperPuTTY.LoadLayoutInNewInstance(layout);
            }
        }

        private void setAsDefaultLayoutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LayoutData layout = (LayoutData)this.listBoxLayouts.SelectedItem;
            if (layout != null)
            {
                try { SuperPuTTY.SetLayoutAsDefault(layout.Name); }
                catch (ConfigurationErrorsException ex)
                {
                    MessageBox.Show(this, ex.Message, "Default Layout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void listBoxLayouts_DoubleClick(object sender, EventArgs e)
        {
            int idx = IndexAtCursor();
            if (idx != -1)
            {
                LayoutData layout = (LayoutData)this.listBoxLayouts.Items[idx];
                if (layout != null)
                {
                    SuperPuTTY.LoadLayout(layout);
                }
            }
            
        }

        int IndexAtCursor()
        {
            Point p = this.listBoxLayouts.PointToClient(Cursor.Position);
            return this.listBoxLayouts.IndexFromPoint(p.X, p.Y);
        }

        private void deleteToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LayoutData layout = (LayoutData)this.listBoxLayouts.SelectedItem;
            if (layout != null && !layout.IsReadOnly)
            {
                if (DialogResult.Yes == MessageBox.Show(this, "Delete Layout (" + layout.Name + ")?", "Delete Layout", MessageBoxButtons.YesNo, MessageBoxIcon.Warning))
                {
                    try { SuperPuTTY.RemoveLayout(layout.Name, true); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                        ex is ArgumentException || ex is ConfigurationErrorsException || ex is InvalidOperationException)
                    {
                        MessageBox.Show(this, "Unable to delete layout: " + ex.Message, "Delete Layout",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
        }

        private void renameToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LayoutData layout = (LayoutData)this.listBoxLayouts.SelectedItem;
            if (layout != null && !layout.IsReadOnly)
            {
                dlgRenameItem renameDialog = new dlgRenameItem
                {
                    DetailName = String.Empty,
                    ItemName = layout.Name,
                    ItemNameValidator = this.ValidateLayoutName
                };
                if (DialogResult.OK == renameDialog.ShowDialog(this))
                {
                    try { SuperPuTTY.RenameLayout(layout, renameDialog.ItemName); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                        || ex is ArgumentException || ex is ConfigurationErrorsException)
                    {
                        MessageBox.Show(this, "Unable to rename layout: " + ex.Message, "Rename Layout",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            
        }

        bool ValidateLayoutName(string name, out string error)
        {
            if (!LayoutData.TryValidateName(name, out error)) return false;
            if (SuperPuTTY.Layouts.Any(layout => string.Equals(layout.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                error = "Layout exists with same name";
                return false;
            }

            error = null;
            return true;
        }
    }
}
