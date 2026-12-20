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
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using WeifenLuo.WinFormsUI.Docking;
using System.IO;
using log4net;
using System.Configuration;
using System.Collections.Generic;
using SuperPutty.Utils;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace SuperPutty
{
    public delegate void PuttyClosedCallback(bool error);

    public class ApplicationPanel : System.Windows.Forms.Panel
    {
        #region Private Member Variables

        private static readonly ILog Log = LogManager.GetLogger(typeof(ApplicationPanel));
        internal const int PuttyBorderWidth = 2;
        private static readonly Color PuttyBorderColor = Color.FromArgb(96, 96, 96);
        private static readonly HashSet<Task> pendingProcessCleanups = new HashSet<Task>();
        private static readonly HashSet<Process> failedProcessCleanups = new HashSet<Process>();

        private static bool RefocusOnVisChanged = Convert.ToBoolean(ConfigurationManager.AppSettings["SuperPuTTY.RefocusOnVisChanged"] ?? "False");
        private static bool LoopWaitForHandle = Convert.ToBoolean(ConfigurationManager.AppSettings["SuperPuTTY.LoopWaitForHandle"] ?? "False");
        private static string ActivatorTypeName = ConfigurationManager.AppSettings["SuperPuTTY.ActivatorTypeName"] ?? typeof(KeyEventWindowActivator).FullName;

        private Process m_Process;
        private bool ownsProcess;
        internal Task ProcessCleanup { get; private set; } = Task.CompletedTask;
        private CancellationTokenSource startupCancellation;
        internal volatile bool ScriptsStopped;
        private bool startupInProgress;
        private bool m_Created = false;
        private IntPtr m_AppWin;
        private IntPtr hostWindow;
        private Panel recreationHost;
        private IntPtr recreationWindow;
        private bool recreationFailed;
        protected virtual Control ManagedRecreationChild { get { return null; } }
        protected virtual IntPtr RecreationWindow { get { return UsesManagedChildHost ? IntPtr.Zero : AppWindowHandle; } }
        protected virtual bool OwnsRecreationWindow(IntPtr window) { return IsProcessWindow(window); }
        protected virtual void FailHandleRecreation()
        {
            ScriptsStopped = true;
            StopHostedProcess();
            StopVncWindowTracker();
            ReleaseWindowEventHooks();
            ReportStartupFailure("The client window could not be restored.");
        }
        private readonly List<NativeHookRegistration> windowEventHooks = new List<NativeHookRegistration>();
        private bool windowEventHooksDisabled;
        private WindowActivator m_windowActivator = null;
        private SuperPutty.Data.ConnectionProtocol proto;
        private int suppressNextForegroundActivation;
        private System.Windows.Forms.Timer vncWindowTracker;

        internal PuttyClosedCallback m_CloseCallback;
        internal Action<string> StartupFailed;
        internal Action<bool> StartupInputChanged;
        internal bool IsWaitingForStartupInput { get; private set; }
        private event Action Captured;

        internal virtual bool ScriptInputReady { get { return !ScriptsStopped && ExternalProcessCaptured; } }

        internal void WhenCaptured(Action action)
        {
            if (ScriptInputReady)
                action();
            else
                Captured += action;
        }

        protected void NotifyWindowCaptured()
        {
            Action captured = Captured;
            Captured = null;
            captured?.Invoke();
        }

        protected void ReportStartupFailure(string message)
        {
            if (StartupFailed != null) StartupFailed(message);
            else m_CloseCallback?.Invoke(true);
        }

        /// <summary>Set the name of the application executable to launch</summary>
        [Category("Data"), Description("The path/file to launch"), DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public string ApplicationName { get; set; }

        [Category("Data"), Description("The parameters to pass to the application being launched"),
        DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public string ApplicationParameters { get; set; }

        [Category("Data"), Description("The starting directory for the putty shell.  Relevant only to cygterm sessions"),
DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public string ApplicationWorkingDirectory { get; set; }

        public virtual IntPtr AppWindowHandle { get { return ExternalProcessCaptured ? this.m_AppWin : IntPtr.Zero; } }

        /// <summary>
        /// Managed child hosts override this to bypass the external-process window
        /// capture and reparenting lifecycle.
        /// </summary>
        protected virtual bool UsesManagedChildHost { get { return false; } }

        private bool UsesPuttyFrame { get { return !UsesManagedChildHost && ctlPuttyPanel.SupportsPuttyRestart(proto); } }

        internal Rectangle HostedWindowBounds
        {
            get
            {
                if (!UsesPuttyFrame)
                    return ClientRectangle;
                return new Rectangle(Math.Min(PuttyBorderWidth, ClientSize.Width / 2),
                    Math.Min(PuttyBorderWidth, ClientSize.Height / 2),
                    Math.Max(0, ClientSize.Width - 2 * PuttyBorderWidth),
                    Math.Max(0, ClientSize.Height - 2 * PuttyBorderWidth));
            }
        }
        
        // Some windows need closed with WM_DESTROY others need closed with WM_CLOSE or they leave zombies
        public bool ApplicationCloseWithDestroy { get; set; }

        #endregion

        public ApplicationPanel(SuperPutty.Data.ConnectionProtocol proto)
        {
            this.ApplicationName = "";
            this.ApplicationParameters = "";
            this.ApplicationWorkingDirectory = "";
            this.proto = proto;
            if (UsesPuttyFrame)
                SetStyle(ControlStyles.ResizeRedraw, true);

            string typeName = string.IsNullOrEmpty(SuperPuTTY.Settings.WindowActivator) ? ActivatorTypeName : SuperPuTTY.Settings.WindowActivator;
            this.m_windowActivator = (WindowActivator)Activator.CreateInstance(Type.GetType(typeName));
            this.Disposed += new EventHandler(ApplicationPanel_Disposed);
            SuperPuTTY.LayoutChanged += new EventHandler<Data.LayoutChangedEventArgs>(SuperPuTTY_LayoutChanged);
            //this.m_windowActivator = new SetFGCombinedWindowActivator();
            SuperPuTTY.Settings.SettingsApplied += Settings_SettingsApplied;
            if (SuperPuTTY.WindowEvents != null)
            {
                SuperPuTTY.WindowEvents.SystemSwitch += new EventHandler<GlobalWindowEventArgs>(OnSystemSwitch);
            }
        }

        void Settings_SettingsApplied(object sender, EventArgs e)
        {
            if (this.UsesManagedChildHost)
            {
                return;
            }

            this.UpdateTitle();
        }

        void ApplicationPanel_Disposed(object sender, EventArgs e)
        {
            ScriptsStopped = true;
            StopHostedProcess();
            StopVncWindowTracker();
            ReleaseRecreationHost();
            this.Disposed -= new EventHandler(ApplicationPanel_Disposed);
            SuperPuTTY.LayoutChanged -= new EventHandler<Data.LayoutChangedEventArgs>(SuperPuTTY_LayoutChanged);
            SuperPuTTY.Settings.SettingsApplied -= Settings_SettingsApplied;
            if (SuperPuTTY.WindowEvents != null)
            {
                SuperPuTTY.WindowEvents.SystemSwitch -= new EventHandler<GlobalWindowEventArgs>(OnSystemSwitch);
            }
            ReleaseWindowEventHooks();
            Captured = null;
            StartupFailed = null;
            StartupInputChanged = null;
            m_CloseCallback = null;
        }

        internal void ReleaseWindowEventHooks()
        {
            this.windowEventHooksDisabled = true;
            // Retain failed registrations so their callbacks cannot be collected
            // and the installing thread can retry cleanup.
            this.windowEventHooks.RemoveAll(hook => hook.TryRemove());
        }

        void SuperPuTTY_LayoutChanged(object sender, Data.LayoutChangedEventArgs e)
        {
            // move 1x after we're done loading
            this.MoveWindow("LayoutChanged");
        }

        public virtual void RefreshAppWindow()
        {
            this.MoveWindow("RefreshWindow");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (UsesPuttyFrame)
                ControlPaint.DrawBorder(e.Graphics, ClientRectangle,
                    PuttyBorderColor, PuttyBorderWidth, ButtonBorderStyle.Solid,
                    PuttyBorderColor, PuttyBorderWidth, ButtonBorderStyle.Solid,
                    PuttyBorderColor, PuttyBorderWidth, ButtonBorderStyle.Solid,
                    PuttyBorderColor, PuttyBorderWidth, ButtonBorderStyle.Solid);
        }

        private void MoveWindow(string src)
        {
            // if there is more than one screen and we're maximizing the window on the non-primary screen
            // and the non-primary screen has greater resolution than the primary, do an extra move window
            if (Screen.AllScreens.Length > 1 && SuperPuTTY.MainForm != null && SuperPuTTY.MainForm.WindowState == FormWindowState.Maximized)
            {
                Screen screen = Screen.FromControl(this);
                Screen primary = Screen.PrimaryScreen;
                int screenArea = screen.WorkingArea.Height * screen.WorkingArea.Width;
                int primaryArea = primary.WorkingArea.Height * primary.WorkingArea.Width;
                if (screen != primary && screenArea > primaryArea)
                {
                    this.MoveWindow("2ndScreenFix", 0, 1);
                }
            }
            MoveWindow(src, 0, 0);
        }

        private void MoveWindow(string src, int x, int y)
        {
            if (!ExternalProcessCaptured) return;
            if (this.UsesManagedChildHost)
            {
                return;
            }

            if (!SuperPuTTY.IsLayoutChanging)
            {
                if (UsesPuttyFrame)
                    RemovePuttyWindowFrame(m_AppWin);
                Rectangle bounds = HostedWindowBounds;
                bool success = NativeMethods.MoveWindow(m_AppWin, x + bounds.X, y + bounds.Y,
                    bounds.Width, bounds.Height, this.Visible);
                if (Log.IsInfoEnabled)
                {
                    Log.InfoFormat("MoveWindow [{3,-15}{4,20}] w={0,4}, h={1,4}, visible={2}, success={5}, hnd={6}", this.Width, this.Height, this.Visible, src, this.Name, success, m_AppWin);
                }
            }
        }

        public virtual bool ReFocusPuTTY(string caller)
        {
            IntPtr window = AppWindowHandle;
            if (!CanRefocusClient(window)) return false;
            if (proto == Data.ConnectionProtocol.RDP) MoveWindow("RestoreTabSwitch");
            // PuTTY preserves its original window style when embedded and may still need top-level activation.
            if (CanRefocusClient(window) && NativeMethods.GetForegroundWindow() != window &&
                ((uint)NativeMethods.GetWindowLong(window, NativeMethods.GWL_STYLE) & NativeMethods.WS_CHILD) == 0)
            {
                Interlocked.Exchange(ref suppressNextForegroundActivation, 1);
                if (!NativeMethods.SetForegroundWindow(window)) Interlocked.Exchange(ref suppressNextForegroundActivation, 0);
            }
            bool focused = TrySetClientFocus(window);
            if (focused && AppWindowHandle == window) NativeMethods.InvalidateRect(window, IntPtr.Zero, false);
            Log.DebugFormat("[{0}] Client keyboard focus requested by {1}; result={2}", window, caller, focused);
            return focused;
        }

        protected bool CanRefocusClient(IntPtr window)
        {
            if (window == IntPtr.Zero || !Visible || !Enabled || IsDisposed || Disposing || !IsHandleCreated ||
                !ExternalProcessCaptured || AppWindowHandle != window) return false;
            if (Parent is ctlPuttyPanel panel && panel.DockPanel != null && panel.DockPanel.ActiveContent != panel) return false;
            var form = ActivationForm;
            if (form == null || !form.IsHandleCreated || !form.Enabled || form.WindowState == FormWindowState.Minimized) return false;
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            return NativeMethods.IsInWindowTree(foreground, form.Handle);
        }

        protected bool TrySetClientFocus(IntPtr window)
        {
            if (!CanRefocusClient(window)) return false;
            if (NativeMethods.HasKeyboardFocus(window)) return true;
            NativeMethods.SetFocus(window);
            if (NativeMethods.HasKeyboardFocus(window)) return true;
            if (!CanRefocusClient(window)) return false;

            uint hostThread = NativeMethods.GetWindowThreadProcessId(Handle, IntPtr.Zero);
            uint clientThread = NativeMethods.GetWindowThreadProcessId(window, IntPtr.Zero);
            if (hostThread == 0 || clientThread == 0 || hostThread == clientThread ||
                !NativeMethods.AttachThreadInput(hostThread, clientThread, true)) return false;
            try
            {
                if (CanRefocusClient(window)) NativeMethods.SetFocus(window);
            }
            finally { NativeMethods.AttachThreadInput(hostThread, clientThread, false); }
            return NativeMethods.HasKeyboardFocus(window);
        }

        /// <summary>
        /// Wait for child process tree to reach final window state.
        /// Process can spawn children and end itself, so try to track it if needed
        ///  and return new process if needed
        /// </summary>
        /// <param name="prc">The first child process to start tracing on</param>
        internal static Task WaitForInputIdleAsync(Process process, int timeoutMs, CancellationToken cancellation)
        {
            return Task.Run(() =>
            {
                Stopwatch elapsed = Stopwatch.StartNew();
                while (elapsed.ElapsedMilliseconds < timeoutMs)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (process.HasExited || process.WaitForInputIdle(Math.Min(100,
                        Math.Max(1, timeoutMs - (int)elapsed.ElapsedMilliseconds))))
                        return;
                }
                throw new TimeoutException("The application did not become ready before the startup timeout.");
            }, cancellation);
        }

        private static bool TryTerminateProcess(Process process)
        {
            try
            {
                if (process != null && !process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception ex)
            {
                Log.Warn("Unable to stop the hosted application", ex);
                return false;
            }
            return true;
        }

        private void StopHostedProcess()
        {
            if (UsesManagedChildHost) return;
            if (startupInProgress)
            {
                // The input-idle worker still owns the Process reference.
                startupCancellation?.Cancel();
                if (ownsProcess) TryTerminateProcess(m_Process);
                return;
            }

            bool graceful = ExternalProcessCaptured &&
                NativeMethods.PostMessage(m_AppWin, (uint)(ApplicationCloseWithDestroy ? NativeMethods.WM_DESTROY : NativeMethods.WM_CLOSE),
                    IntPtr.Zero, IntPtr.Zero);
            ReleaseHostedProcess(graceful);
        }

        private void ReleaseHostedProcess(bool graceful)
        {
            Process process = m_Process;
            m_Process = null;
            m_AppWin = IntPtr.Zero;
            if (process == null || !ownsProcess) return;
            ownsProcess = false;
            process.Exited -= HostedProcessExited;
            ProcessCleanup = FinishHostedProcessAsync(process, graceful);
            if (!ProcessCleanup.IsCompleted)
            {
                lock (pendingProcessCleanups) pendingProcessCleanups.Add(ProcessCleanup);
                _ = ProcessCleanup.ContinueWith(completed =>
                {
                    lock (pendingProcessCleanups) pendingProcessCleanups.Remove(completed);
                }, TaskScheduler.Default);
            }
        }

        internal static void WaitForProcessCleanups()
        {
            Task[] pending;
            lock (pendingProcessCleanups)
            {
                pending = new Task[pendingProcessCleanups.Count];
                pendingProcessCleanups.CopyTo(pending);
            }
            try
            {
                if (!Task.WaitAll(pending, 2500))
                    Log.Warn("Timed out waiting for hosted clients to close.");
            }
            catch (AggregateException ex) { Log.Warn("Unable to release a hosted client on shutdown.", ex); }
        }

        private static async Task FinishHostedProcessAsync(Process process, bool graceful)
        {
            bool retry = false;
            try
            {
                if (graceful)
                {
                    var elapsed = Stopwatch.StartNew();
                    while (elapsed.ElapsedMilliseconds < 1500)
                    {
                        try { if (process.HasExited) return; }
                        catch (InvalidOperationException) { return; }
                        catch (Win32Exception) { break; }
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                }
                retry = !TryTerminateProcess(process);
            }
            finally
            {
                if (retry)
                {
                    // Keep the original owned process reference after the tab releases it.
                    lock (failedProcessCleanups) failedProcessCleanups.Add(process);
                }
                else process.Dispose();
            }
        }

        internal static Process[] GetFailedProcessCleanups()
        {
            lock (failedProcessCleanups)
            {
                failedProcessCleanups.RemoveWhere(process =>
                {
                    try { if (!process.HasExited) return false; }
                    catch (Win32Exception) { return false; }
                    catch (InvalidOperationException) { }
                    process.Dispose();
                    return true;
                });
                var processes = new Process[failedProcessCleanups.Count];
                failedProcessCleanups.CopyTo(processes);
                return processes;
            }
        }

        internal static int RetryFailedProcessCleanups(IEnumerable<Process> candidates)
        {
            int failed = 0;
            foreach (var process in candidates)
            {
                lock (failedProcessCleanups)
                    if (!failedProcessCleanups.Remove(process)) continue;

                if (TryTerminateProcess(process)) process.Dispose();
                else
                {
                    lock (failedProcessCleanups) failedProcessCleanups.Add(process);
                    failed++;
                }
            }
            return failed;
        }

        private void HostedProcessExited(object sender, EventArgs e)
        {
            // Do not handle Exited inline during Start or HasExited.
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!ReferenceEquals(sender, m_Process) || IsDisposed || Disposing) return;
                    if (!startupInProgress)
                    {
                        ScriptsStopped = true;
                        StopVncWindowTracker();
                        ReleaseWindowEventHooks();
                        ReleaseHostedProcess(false);
                        m_CloseCallback?.Invoke(false);
                    }
                    // During startup the capture loop reports a more useful failure and releases the process.
                }));
            }
            catch (InvalidOperationException) { }
        }

        internal static bool TryGetProcessWindow(Process process, out IntPtr window)
        {
            window = IntPtr.Zero;
            try
            {
                process.Refresh();
                if (process.HasExited)
                    return false;
                window = process.MainWindowHandle;
                return true;
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The viewer can exit between HasExited and MainWindowHandle.
                return false;
            }
        }

        internal static void ReparentWindow(IntPtr child, IntPtr parent, bool preserveWindowStyle = false)
        {
            if (!NativeMethods.IsWindow(child) || !NativeMethods.IsWindow(parent))
                throw new InvalidOperationException("The application or host window no longer exists.");
            NativeMethods.ClearLastError(0);
            int originalStyle = NativeMethods.GetWindowLong(child, NativeMethods.GWL_STYLE);
            int error = Marshal.GetLastWin32Error();
            if (originalStyle == 0 && error != 0)
                throw new Win32Exception(error);
            // PuTTY uses top-level activation for its active-terminal state. Keep
            // its established hosting style instead of converting it to WS_CHILD.
            int childStyle = preserveWindowStyle ? originalStyle :
                unchecked((int)(((uint)originalStyle | NativeMethods.WS_CHILD) & ~NativeMethods.WS_POPUP));
            NativeMethods.ClearLastError(0);
            int previousStyle = NativeMethods.SetWindowLong(child, NativeMethods.GWL_STYLE, childStyle);
            error = Marshal.GetLastWin32Error();
            if (previousStyle == 0 && error != 0)
                throw new Win32Exception(error, "Unable to prepare the application window for embedding.");
            try
            {
                NativeMethods.ClearLastError(0);
                IntPtr previousParent = NativeMethods.SetParent(child, parent);
                error = Marshal.GetLastWin32Error();
                if (previousParent == IntPtr.Zero && error != 0)
                    throw new Win32Exception(error, "Unable to embed the application window.");
                if (NativeMethods.GetAncestor(child, 1 /* GA_PARENT, excludes owner */) != parent)
                {
                    NativeMethods.SetParent(child, previousParent);
                    throw new InvalidOperationException("The application window was not embedded in its host.");
                }
            }
            catch
            {
                NativeMethods.SetWindowLong(child, NativeMethods.GWL_STYLE, originalStyle);
                throw;
            }
        }

        internal static bool CaptureTimedOut(Data.ConnectionProtocol protocol, bool windowPresented,
            long elapsedMilliseconds, int timeoutMilliseconds)
        {
            // An external RDP client may be waiting on a person to finish authentication.
            return !(protocol == Data.ConnectionProtocol.RDP && windowPresented) &&
                elapsedMilliseconds >= timeoutMilliseconds;
        }

        internal static bool RemovePuttyWindowFrame(IntPtr window)
        {
            if (!NativeMethods.IsWindow(window))
                return false;
            int originalStyle = NativeMethods.GetWindowLong(window, NativeMethods.GWL_STYLE);
            int originalExtendedStyle = NativeMethods.GetWindowLong(window, NativeMethods.GWL_EXSTYLE);
            // Keep PuTTY's top-level activation and scrollbars. WS_CHILD breaks
            // its active-terminal state and keyboard input when switching tabs.
            int style = unchecked((int)((uint)originalStyle & ~(NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME)));
            int extendedStyle = unchecked((int)((uint)originalExtendedStyle &
                ~(NativeMethods.WS_EX_DLGMODALFRAME | NativeMethods.WS_EX_WINDOWEDGE |
                  NativeMethods.WS_EX_CLIENTEDGE | NativeMethods.WS_EX_STATICEDGE)));
            if (style == originalStyle && extendedStyle == originalExtendedStyle)
                return false;
            int flags = NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;
            try
            {
                if (style != originalStyle)
                    SetFrameStyle(window, NativeMethods.GWL_STYLE, style);
                if (extendedStyle != originalExtendedStyle)
                    SetFrameStyle(window, NativeMethods.GWL_EXSTYLE, extendedStyle);
                if (!NativeMethods.SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, flags))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return true;
            }
            catch (Win32Exception ex)
            {
                NativeMethods.SetWindowLong(window, NativeMethods.GWL_STYLE, originalStyle);
                NativeMethods.SetWindowLong(window, NativeMethods.GWL_EXSTYLE, originalExtendedStyle);
                NativeMethods.SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, flags);
                Log.Warn("Unable to remove the embedded PuTTY window frame", ex);
                return false;
            }
        }

        private static void SetFrameStyle(IntPtr window, int index, int style)
        {
            NativeMethods.ClearLastError(0);
            int previous = NativeMethods.SetWindowLong(window, index, style);
            int error = Marshal.GetLastWin32Error();
            if (previous == 0 && error != 0)
                throw new Win32Exception(error);
        }

        private void RefreshPuttyFrame()
        {
            if (!UsesPuttyFrame || !Visible || SuperPuTTY.IsLayoutChanging || !ExternalProcessCaptured)
                return;
            bool changed = RemovePuttyWindowFrame(m_AppWin);
            Rectangle bounds = HostedWindowBounds;
            Point origin = PointToScreen(bounds.Location);
            var actual = new NativeMethods.RECT();
            if (changed || (NativeMethods.GetWindowRect(m_AppWin, ref actual) &&
                (actual.Left != origin.X || actual.Top != origin.Y ||
                 actual.Right - actual.Left != bounds.Width || actual.Bottom - actual.Top != bounds.Height)))
                MoveWindow("PuttyFrameChanged");
        }

        private void AttachToWindow()
        {
            if (m_AppWin != IntPtr.Zero && !IsProcessWindow(m_AppWin))
                throw new InvalidOperationException("The application window no longer belongs to the launched process.");
            if (this.m_AppWin != IntPtr.Zero)
            {
                // Set the application as a child of the parent form
                ReparentWindow(m_AppWin, hostWindow, ctlPuttyPanel.SupportsPuttyRestart(this.proto));

                // Show it! (must be done before we set the windows visibility parameters below
                NativeMethods.ShowWindow(m_AppWin, NativeMethods.WindowShowStyle.Maximize);

                // set window parameters (how it's displayed)
                if (UsesPuttyFrame)
                    RemovePuttyWindowFrame(m_AppWin);
                else
                {
                    long lStyle = NativeMethods.GetWindowLong(m_AppWin, NativeMethods.GWL_STYLE);
                    lStyle &= ~NativeMethods.WS_BORDER;
                    if (this.proto == SuperPutty.Data.ConnectionProtocol.VNC)
                        lStyle |= NativeMethods.WS_HSCROLL | NativeMethods.WS_VSCROLL;
                    NativeMethods.SetWindowLong(m_AppWin, NativeMethods.GWL_STYLE, unchecked((int)lStyle));
                }
                // Hooks are process-scoped and remain valid when VNC replaces its window.
                if (this.windowEventHooks.Count == 0)
                {
                    NativeMethods.WinEventDelegate lpfnWinEventProc = new NativeMethods.WinEventDelegate(WinEventProc);
                    RegisterWinEventHook(NativeMethods.WinEvents.EVENT_OBJECT_NAMECHANGE, lpfnWinEventProc);
                    RegisterWinEventHook(NativeMethods.WinEvents.EVENT_SYSTEM_FOREGROUND, lpfnWinEventProc);
                    if (UsesPuttyFrame)
                        RegisterWinEventHook(NativeMethods.WinEvents.EVENT_OBJECT_LOCATIONCHANGE, lpfnWinEventProc);
                }
            }
        }

        private int GetMaxWindowPoolingTime()
        {
            return this.proto == SuperPutty.Data.ConnectionProtocol.RDP ? 30 : 10;
        }

        private void StopVncWindowTracker()
        {
            if (vncWindowTracker != null)
            {
                vncWindowTracker.Stop();
                vncWindowTracker.Dispose();
                vncWindowTracker = null;
            }
        }

        internal static bool IsTigerVncDesktopWindow(IntPtr window)
        {
            if (window == IntPtr.Zero || !NativeMethods.IsWindow(window))
                return false;
            StringBuilder title = new StringBuilder(512);
            NativeMethods.GetWindowText(window, title, title.Capacity);
            // TigerVNC's DesktopWindow adds this suffix to the server's desktop name.
            // Authentication, certificate and options dialogs do not use it.
            string caption = title.ToString();
            return caption.EndsWith(" - TigerVNC", StringComparison.Ordinal) ||
                caption.Contains(" - TigerVNC (");
        }

        internal static IntPtr FindTigerVncDesktopWindow(uint processId)
        {
            IntPtr result = IntPtr.Zero;
            NativeMethods.EnumDesktopWindows(IntPtr.Zero, delegate(IntPtr window, IntPtr parameter)
            {
                uint owner;
                NativeMethods.GetWindowThreadProcessId(window, out owner);
                if (owner == processId && NativeMethods.IsWindowVisible(window) && IsTigerVncDesktopWindow(window))
                {
                    result = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private void TrackVncWindow(object sender, EventArgs e)
        {
            if (IsDisposed || Disposing || m_Process == null || m_Process.HasExited)
            {
                StopVncWindowTracker();
                return;
            }
            // Keep a captured desktop even when its tab is hidden. Dialogs must
            // never replace it; only look again after the desktop is destroyed.
            if (IsTigerVncDesktopWindow(m_AppWin))
                return;
            IntPtr window = FindTigerVncDesktopWindow((uint)m_Process.Id);
            if (window == IntPtr.Zero)
                return;

            Log.InfoFormat("Replacing VNC startup window {0} with desktop window {1}", m_AppWin, window);
            m_AppWin = window;
            try
            {
                this.AttachToWindow();
                this.MoveWindow("VncDesktopCapture");
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
            {
                m_AppWin = IntPtr.Zero;
                StopVncWindowTracker();
                Log.Warn("Unable to embed the VNC desktop", ex);
                SuperPuTTY.ReportStatus("The VNC desktop could not be embedded. Close and reopen the session to retry.");
            }
        }

        private bool IsWindowAppliesForInherit(IntPtr hWnd)
        {
            switch (this.proto)
            {
                case SuperPutty.Data.ConnectionProtocol.RDP:
                    StringBuilder winTitleBuf = new StringBuilder(256);
                    int winTitleLen = NativeMethods.GetWindowText(hWnd, winTitleBuf, winTitleBuf.Capacity - 1);
                    if (winTitleLen > 0 && (winTitleBuf.ToString().Contains(" - Remote Desktop Connection") || winTitleBuf.ToString().Contains("FreeRDP: ")))
                        return true;
                    return false;
                default:
                    return true;
            }
        }

        #region Focus Change Handling
        /*************************** Begin Hack to watch for windows focus change events **************************************
        * This is based on this form post:
        * http://social.msdn.microsoft.com/Forums/en-US/clr/thread/c04e343f-f2e7-469a-8a54-48ca84f78c28
        *
        * The idea is to watch for the EVENT_SYSTEM_FOREGROUND window, and when we see that from the putty terminal window
        * bring the superputty window to the foreground
         * 
         * Other hacks:
         * http://stackoverflow.com/questions/4867210/how-to-bring-a-window-foreground-using-c
         * http://stackoverflow.com/questions/46030/c-sharp-force-form-focus
        */

        bool isSwitchingViaAltTab = false;

        void OnSystemSwitch(object sender, GlobalWindowEventArgs e)
        {
            switch (e.eventType)
            {
                case (uint)NativeMethods.WinEvents.EVENT_SYSTEM_SWITCHSTART:
                    this.isSwitchingViaAltTab = true;
                    break;
                case (uint)NativeMethods.WinEvents.EVENT_SYSTEM_SWITCHEND:
                    this.isSwitchingViaAltTab = false;
                    break;
            }
        }

        void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            NativeCallbackGuard.WindowEvent(() => !this.windowEventHooksDisabled && !IsDisposed && !Disposing,
                () => HandleWindowEvent(eventType, hwnd, idObject, idChild), ReportWindowEventFailure);
        }

        private void HandleWindowEvent(uint eventType, IntPtr hwnd, int idObject, int idChild)
        {
            if (m_AppWin != hwnd || !ExternalProcessCaptured)
                return;

            switch (eventType)
            {
                case (uint)NativeMethods.WinEvents.EVENT_OBJECT_LOCATIONCHANGE:
                    // Change Settings can restore PuTTY's frame styles. Repair
                    // only actual window changes, ignoring caret/scrollbar events.
                    if (UsesPuttyFrame && idObject == 0 && idChild == 0)
                        RunOnUiThread(RefreshPuttyFrame);
                    break;
                case (uint)NativeMethods.WinEvents.EVENT_OBJECT_NAMECHANGE:
                    RunOnUiThread(UpdateTitle);
                    break;
                case (uint)NativeMethods.WinEvents.EVENT_SYSTEM_FOREGROUND:
                    if (Interlocked.Exchange(ref suppressNextForegroundActivation, 0) == 0)
                    {
                        RunOnUiThread(UpdateForeground);
                    }
                    break;
            }
        }

        internal Form ActivationForm
        {
            get
            {
                // DockContent is itself a Form, so FindForm returns the embedded
                // tab. Walk through it to the actual desktop window instead.
                Form form = null;
                for (Control control = this; control != null; control = control.Parent)
                    if (control is Form candidate && candidate.TopLevel) form = candidate;
                return form ?? SuperPuTTY.MainForm;
            }
        }

        void UpdateForeground()
        {
            // if we got the EVENT_SYSTEM_FOREGROUND, and the hwnd is the putty terminal hwnd (m_AppWin)
            // then bring the SuperPuTTY window to the foreground
            if (m_AppWin != NativeMethods.GetForegroundWindow())
            {
                return;
            }

            Log.DebugFormat("[{0}] HandlingForegroundEvent", m_AppWin);

            // This is the easiest way I found to get the superputty window to be brought to the top
            // if you leave TopMost = true; then the window will always be on top.
            if (this.TopLevelControl != null)
            {
                Form form = ActivationForm;
                if (form == null || form.WindowState == FormWindowState.Minimized)
                {
                    return;
                }

                DesktopWindow window = DesktopWindow.GetFirstDesktopWindow();
                this.m_windowActivator.ActivateForm(form, window, m_AppWin);

                // focus back to putty via setting active dock panel
                ctlPuttyPanel parent = (ctlPuttyPanel)this.Parent;
                if (parent != null && parent.DockPanel != null)
                {
                    if (parent.DockPanel.ActiveDocument != parent && parent.DockState == DockState.Document)
                    {
                        string activeDoc = parent.DockPanel.ActiveDocument != null
                            ? ((ToolWindow)parent.DockPanel.ActiveDocument).Text : "?";
                        Log.InfoFormat("[{0}] Setting Active Document: {1} -> {2}", m_AppWin, activeDoc, parent.Text);
                        parent.Show();
                    }
                    else
                    {
                        // give focus back
                        this.ReFocusPuTTY("WinEventProc-FG, AltTab=" + isSwitchingViaAltTab);
                    }
                }
            }
        }

        private void RegisterWinEventHook(NativeMethods.WinEvents eventType, NativeMethods.WinEventDelegate callback)
        {
            uint eventId = (uint)eventType;
            uint processId = (uint)m_Process.Id;
            this.windowEventHooks.Add(new NativeHookRegistration(callback,
                () => NativeMethods.SetWinEventHook(eventId, eventId, IntPtr.Zero, callback,
                    processId, 0, NativeMethods.WINEVENT_OUTOFCONTEXT), NativeMethods.UnhookWinEvent,
                eventType + " for process " + processId));
        }

        private static void ReportWindowEventFailure(Exception failure)
        {
            Log.Error("Error handling a hosted-window notification", failure);
        }

        private void RunOnUiThread(Action action)
        {
            if (action == null || IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }

            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (!IsDisposed && !Disposing)
                        {
                            NativeCallbackGuard.WindowEvent(() => !this.windowEventHooksDisabled,
                                action, ReportWindowEventFailure);
                        }
                    }));
                }
                else
                {
                    NativeCallbackGuard.WindowEvent(() => !this.windowEventHooksDisabled,
                        action, ReportWindowEventFailure);
                }
            }
            catch (InvalidOperationException)
            {
                // The panel was disposed after the WinEvent callback was delivered.
            }
        }

        private void UpdateTitle()
        {
            string controlText;
            if (!TryReadWindowTitle(AppWindowHandle, out controlText) || !(this.Parent is ctlPuttyPanel))
                return;
            string parentText = ((ctlPuttyPanel)this.Parent).TextOverride;

            switch ((SuperPutty.frmSuperPutty.TabTextBehavior)Enum.Parse(typeof(frmSuperPutty.TabTextBehavior), SuperPuTTY.Settings.TabTextBehavior))
            {
                case frmSuperPutty.TabTextBehavior.Static:
                    this.Parent.Text = parentText;
                    break;
                case frmSuperPutty.TabTextBehavior.Dynamic:
                    this.Parent.Text = controlText;
                    break;
                case frmSuperPutty.TabTextBehavior.Mixed:
                    this.Parent.Text = parentText + ": " + controlText;
                    break;
            }
        }

        public event EventHandler InnerApplicationFocused;

        // Remove in a future cleanup. The focus code never calls this event raiser.
        void OnInnerApplicationFocused()
        {
            if (this.InnerApplicationFocused != null)
            {
                this.InnerApplicationFocused(this, EventArgs.Empty);
            }
        }

        /*************************** End Hack to watch for windows focus change events ***************************************/
        #endregion

        #region Base Overrides
       
        /// <summary>
        /// Force redraw of control when size changes
        /// </summary>
        /// <param name="e">Not used</param>
        protected override void OnSizeChanged(EventArgs e)
        {
            this.Invalidate();
            base.OnSizeChanged(e);
        }
       
        /// <summary>
        /// Create (start) the hosted application when the parent becomes visible
        /// </summary>
        /// <param name="e">Not used</param>
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (UsesManagedChildHost) return;
            EnsureStarted();

            if (Visible && ExternalProcessCaptured)
            {
                MoveWindow("OnVisChanged");
                if (RefocusOnVisChanged && Parent is ctlPuttyPanel panel)
                    panel.SetFocusToChildApplication("OnVisChanged");
            }
        }

        internal virtual void EnsureStarted()
        {
            if (m_Created || !Visible || IsDisposed || Disposing || !IsHandleCreated) return;
            m_Created = true;
            _ = StartHostedProcessAsync();
        }

        private async Task StartHostedProcessAsync()
        {
            startupInProgress = true;
            startupCancellation = new CancellationTokenSource();
            CancellationToken cancellation = startupCancellation.Token;
            bool captured = false;
            string failure = null;
            try
            {
                if (!File.Exists(ApplicationName))
                {
                    failure = "The client executable is missing. Check its path in " + dlgFindPutty.AdvancedOptionsMenuPath + ".";
                    return;
                }

                m_Process = new Process
                {
                    EnableRaisingEvents = true,
                    StartInfo =
                    {
                        FileName = ApplicationName,
                        Arguments = ApplicationParameters,
                        WindowStyle = ProcessWindowStyle.Maximized
                    }
                };
                if (!String.IsNullOrEmpty(ApplicationWorkingDirectory) && Directory.Exists(ApplicationWorkingDirectory))
                    m_Process.StartInfo.WorkingDirectory = ApplicationWorkingDirectory;

                m_Process.Exited += HostedProcessExited;
                ownsProcess = true;
                if (!m_Process.Start())
                    throw new InvalidOperationException("The client could not be started.");

                int windowTimeout = GetMaxWindowPoolingTime() * 1000;
                await WaitForInputIdleAsync(m_Process, windowTimeout, cancellation);
                Stopwatch captureWait = Stopwatch.StartNew();
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    IntPtr window;
                    if (!TryGetProcessWindow(m_Process, out window))
                    {
                        failure = "The client exited before its window could be attached.";
                        return;
                    }
                    bool windowPresented = window != IntPtr.Zero && NativeMethods.IsWindowVisible(window);
                    if (windowPresented && IsWindowAppliesForInherit(window))
                    {
                        m_AppWin = window;
                        break;
                    }
                    bool waitingForInput = proto == Data.ConnectionProtocol.RDP && windowPresented;
                    if (waitingForInput != IsWaitingForStartupInput)
                    {
                        IsWaitingForStartupInput = waitingForInput;
                        if (!waitingForInput) captureWait.Restart();
                        StartupInputChanged?.Invoke(waitingForInput);
                    }
                    if ((!LoopWaitForHandle && proto != Data.ConnectionProtocol.RDP) ||
                        CaptureTimedOut(proto, windowPresented, captureWait.ElapsedMilliseconds, windowTimeout))
                        throw new TimeoutException("No application window appeared before the capture timeout.");
                    await Task.Delay(50, cancellation);
                }

                if (SuperPuTTY.PuTTYAppName + " Command Line Error" == m_Process.MainWindowTitle)
                {
                    failure = "PuTTY rejected the command-line options. Check the saved connection settings.";
                    return;
                }
                AttachToWindow();
                if (!ExternalProcessCaptured)
                    throw new InvalidOperationException("The application window could not be attached.");
                if (Visible) MoveWindow("Startup");
                if (proto == Data.ConnectionProtocol.VNC && VNCStartInfo.IsTigerVncExecutable(ApplicationName))
                {
                    vncWindowTracker = new System.Windows.Forms.Timer { Interval = 200 };
                    vncWindowTracker.Tick += TrackVncWindow;
                    vncWindowTracker.Start();
                }
                captured = true;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception || ex is TimeoutException ||
                ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    Log.Warn("Unable to start hosted application", ex);
                    failure = ex is TimeoutException
                        ? "The client timed out before its window could be attached."
                        : "The client could not be started or attached. Check its path and connection settings.";
                }
            }
            finally
            {
                startupInProgress = false;
                IsWaitingForStartupInput = false;
                startupCancellation.Dispose();
                startupCancellation = null;
                if (!captured || cancellation.IsCancellationRequested)
                {
                    StopVncWindowTracker();
                    ReleaseHostedProcess(false);
                    if (failure != null && !IsDisposed && !Disposing)
                        ReportStartupFailure(failure);
                }
            }
            if (captured && !cancellation.IsCancellationRequested) NotifyWindowCaptured();
        }

        
        /// <summary>
        /// Preserve the hosted application across temporary host handle replacement.
        /// </summary>
        protected override void DestroyHandle()
        {
            // Move the native child before Windows destroys its parent HWND.
            // HandleDestroyed is too late to protect the native child lifecycle.
            if (RecreatingHandle)
            {
                Control managed = ManagedRecreationChild;
                IntPtr window = RecreationWindow;
                if (managed != null || window != IntPtr.Zero)
                {
                    recreationHost = new Panel();
                    try
                    {
                        if (managed != null) managed.Parent = recreationHost;
                        else ReparentWindow(window, recreationHost.Handle, true);
                        recreationWindow = window;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
                    {
                        Log.Warn("Unable to preserve the client during handle recreation.", ex);
                        ReleaseRecreationHost();
                        recreationFailed = true;
                    }
                }
            }
            base.DestroyHandle();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (!RecreatingHandle)
            {
                ScriptsStopped = true;
                StopHostedProcess();
                StopVncWindowTracker();
            }
            hostWindow = IntPtr.Zero;
            base.OnHandleDestroyed(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            hostWindow = Handle;
            base.OnHandleCreated(e);
            bool failed = recreationFailed;
            recreationFailed = false;
            if (recreationHost != null)
            {
                try
                {
                    Control managed = ManagedRecreationChild;
                    if (managed != null) managed.Parent = this;
                    else
                    {
                        if (!OwnsRecreationWindow(recreationWindow))
                            throw new InvalidOperationException("The preserved client window is no longer available.");
                        ReparentWindow(recreationWindow, hostWindow, true);
                    }
                    RefreshAppWindow();
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
                {
                    Log.Warn("Unable to restore the client after handle recreation.", ex);
                    failed = true;
                }
                finally { ReleaseRecreationHost(); }
            }
            if (failed) FailHandleRecreation();
        }

        private void ReleaseRecreationHost()
        {
            Panel parking = recreationHost;
            recreationHost = null;
            recreationWindow = IntPtr.Zero;
            parking?.Dispose();
        }

        /// <summary>
        /// Refresh the hosted applications window when the parent changes size
        /// </summary>
        /// <param name="e"></param>
        protected override void OnResize(EventArgs e)
        {
            if (this.UsesManagedChildHost)
            {
                base.OnResize(e);
                return;
            }

            // if valid
            if (ExternalProcessCaptured)
            {
                // if not minimizing && visible
                if (this.Height > 0 && this.Width > 0 && this.Visible)
                {
                    this.MoveWindow("OnResize");
                }
            }
            base.OnResize(e);
        }

        private bool IsProcessWindow(IntPtr window)
        {
            Process process = m_Process;
            if (window == IntPtr.Zero || !NativeMethods.IsWindow(window) || process == null) return false;
            try
            {
                uint owner;
                return !process.HasExited && NativeMethods.GetWindowThreadProcessId(window, out owner) != 0 && owner == (uint)process.Id;
            }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        public virtual bool ExternalProcessCaptured
        {
            get
            {
                IntPtr window = m_AppWin;
                IntPtr host = hostWindow;
                return host != IntPtr.Zero && IsProcessWindow(window) && NativeMethods.GetAncestor(window, 1) == host;
            }
        }

        public virtual SessionConnectionState ConnectionState
        {
            get
            {
                if (IsDisposed || Disposing) return SessionConnectionState.Disconnected;
                if (UsesManagedChildHost)
                    return ExternalProcessCaptured ? SessionConnectionState.Connected : SessionConnectionState.Unknown;
                if (startupInProgress) return SessionConnectionState.Connecting;
                if (m_Process == null) return SessionConnectionState.Disconnected;
                // PuTTY and other external clients may keep their window/process
                // after disconnecting. Neither their title nor a TCP socket proves
                // that the remote session is usable: keep the close warning.
                try { return m_Process.HasExited ? SessionConnectionState.Disconnected : SessionConnectionState.Unknown; }
                catch (InvalidOperationException) { return SessionConnectionState.Unknown; }
            }
        }

        /// <summary>Conservative close protection; an unknown connection still needs confirmation.</summary>
        public virtual bool IsSessionActive { get { return ConnectionState != SessionConnectionState.Disconnected; } }

        internal static bool TryReadWindowTitle(IntPtr window, out string title)
        {
            title = null;
            if (window == IntPtr.Zero || !NativeMethods.IsWindow(window))
                return false;
            // Bound both calls, including when the target thread keeps pumping messages.
            const uint flags = 0x0002 | 0x0020; // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
            UIntPtr result;
            if (NativeMethods.SendMessageTimeout(window, NativeMethods.WM_GETTEXTLENGTH,
                IntPtr.Zero, IntPtr.Zero, flags, 100, out result) == IntPtr.Zero)
                return false;
            int capacity = (int)Math.Min(result.ToUInt64(), 32767UL) + 1;
            StringBuilder text = new StringBuilder(capacity);
            if (NativeMethods.SendMessageTimeout(window, NativeMethods.WM_GETTEXT,
                new IntPtr(capacity), text, flags, 100, out result) == IntPtr.Zero)
                return false;
            title = text.ToString();
            return true;
        }

        #endregion    
    
    }

}
