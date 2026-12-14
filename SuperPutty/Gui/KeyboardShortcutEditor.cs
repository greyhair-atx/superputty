using System;
using System.Windows.Forms;
using SuperPutty.Data;

namespace SuperPutty.Gui
{
    public partial class KeyboardShortcutEditor : Form
    {
        KeyboardShortcut KeyboardShortcut { get; set; }

        public KeyboardShortcutEditor()
        {
            InitializeComponent();
            SuperPutty.Gui.ThemeManager.Apply(this);
            this.KeyboardShortcut = new KeyboardShortcut();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            this.BeginInvoke(new Action(DoFocus));
        }

        void DoFocus()
        {
            this.textBoxKeys.Focus();
        }

        /// <summary>
        /// Show dialog to edit shortcut
        /// </summary>
        /// <param name="parent"></param>
        /// <param name="shortcut"></param>
        /// <returns>return null if canceled</returns>
        public DialogResult ShowDialog(IWin32Window parent, KeyboardShortcut shortcut)
        {
            // init values
            this.Text = string.Format("Edit Shortcut - {0}", shortcut.Name);
            this.KeyboardShortcut.Key = shortcut.Key;
            this.KeyboardShortcut.Modifiers = shortcut.Modifiers;
            UpdateShortcutDisplay();

            // show dialog
            DialogResult result = ShowDialog(parent);
            if (result == DialogResult.OK)
            {
                // update values
                shortcut.Key = this.KeyboardShortcut.Key;
                shortcut.Modifiers = this.KeyboardShortcut.Modifiers;
            }

            return result;
        }

        private void textBoxKeys_KeyDown(object sender, KeyEventArgs e)
        {
            this.KeyboardShortcut.Key = e.KeyCode;
            this.KeyboardShortcut.Modifiers = e.Modifiers;

            UpdateShortcutDisplay();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private void buttonOK_Click(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.OK;
        }

        private void buttonCancel_Click(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.Cancel;
        }

        private void buttonClear_Click(object sender, EventArgs e)
        {
            this.KeyboardShortcut.Clear();
            UpdateShortcutDisplay();
        }

        private void UpdateShortcutDisplay()
        {
            textBoxKeys.Text = KeyboardShortcut.ShortcutString;
            Keys keys = KeyboardShortcut.Key | KeyboardShortcut.Modifiers;
            buttonOK.Enabled = keys == Keys.None || KeyboardShortcut.CanAssign(keys);
        }


    }
}
