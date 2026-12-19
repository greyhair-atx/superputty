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
using System.ComponentModel;
using System.Windows.Forms;
using SuperPutty.Gui;
using WeifenLuo.WinFormsUI.Docking;

namespace SuperPutty
{
    public partial class ToolWindow : DockContent
    {
        private bool checkingLayoutClose;
        protected bool LayoutCloseApproved { get; private set; }
        protected bool IsLayoutClose { get { return checkingLayoutClose || LayoutCloseApproved; } }

        public ToolWindow()
        {
            InitializeComponent();

            ThemeManager.Apply(this);
        }

        public new void Show(DockPanel panel)
        {
            ShowInWorkspace(panel, () => base.Show(panel));
        }

        public new void Show(DockPanel panel, DockState state)
        {
            ShowInWorkspace(panel, () => base.Show(panel, state));
        }

        private void ShowInWorkspace(DockPanel panel, Action show)
        {
            if (frmSuperPutty.DeferLayoutOpen(panel, () =>
            {
                if (!IsDisposed && !panel.IsDisposed) show();
            })) return;

            show();
        }

        internal bool PrepareLayoutClose()
        {
            if (IsLayoutClose || OwnedForms.Length > 0 || MdiChildren.Length > 0) return false;

            checkingLayoutClose = true;
            try
            {
                var args = new FormClosingEventArgs(CloseReason.UserClosing, !Validate(true));
                OnClosing(args);
                OnFormClosing(args);
                return !args.Cancel;
            }
            finally { checkingLayoutClose = false; }
        }

        internal void CloseAfterLayoutApproval()
        {
            var autoValidate = AutoValidate;
            LayoutCloseApproved = true;
            try
            {
                // Validation and close handlers have already run for every window.
                AutoValidate = AutoValidate.Disable;
                Close();
            }
            finally
            {
                LayoutCloseApproved = false;
                if (!IsDisposed) AutoValidate = autoValidate;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!LayoutCloseApproved) base.OnClosing(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!LayoutCloseApproved) base.OnFormClosing(e);
        }
    }
}
