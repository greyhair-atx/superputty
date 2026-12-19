using System;
using System.Linq;
using SuperPutty.Data;
using log4net;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace SuperPutty.Utils
{
    public class PuttyStartInfo
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(PuttyStartInfo));

        private static readonly Regex regExEnvVars = new Regex(@"(%\w+%)");

        public static String GetExecutable(SessionData session)
        {
            switch (session.Proto)
            {
                case ConnectionProtocol.Mintty:
                    return TryParseEnvVars(SuperPuTTY.Settings.MinttyExe);

                case ConnectionProtocol.VNC:
                    return TryParseEnvVars(SuperPuTTY.Settings.VNCExe);

                case ConnectionProtocol.RDP:
                    return TryParseEnvVars(SuperPuTTY.Settings.RDPExe);

                case ConnectionProtocol.WINCMD:
                case ConnectionProtocol.PS:
                    return Environment.ExpandEnvironmentVariables("%systemroot%\\system32\\conhost.exe");

                default:
                    return TryParseEnvVars(SuperPuTTY.Settings.PuttyExe);
            }
        }

        internal static string GetConsoleClientExecutable(ConnectionProtocol protocol)
        {
            switch (protocol)
            {
                case ConnectionProtocol.WINCMD:
                    return Path.Combine(Environment.SystemDirectory, "cmd.exe");
                case ConnectionProtocol.PS:
                    return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                default:
                    return null;
            }
        }

        internal static ProcessStartInfo CreateElevatedConsoleStartInfo(ConnectionProtocol protocol)
        {
            string executable = GetConsoleClientExecutable(protocol);
            if (executable == null)
                throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "A local console protocol is required.");

            return new ProcessStartInfo
            {
                FileName = executable,
                // Start an interactive shell without startup commands from profiles or AutoRun.
                Arguments = protocol == ConnectionProtocol.WINCMD ? "/d /q" : "-NoLogo -NoProfile",
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = true,
                Verb = "runas"
            };
        }

        public PuttyStartInfo(SessionData session)
        {
            string argsToLog = null;
            bool puttyArguments = false;

            this.Executable = GetExecutable(session);

            if (session.Proto == ConnectionProtocol.Cygterm)
            {
                CygtermStartInfo cyg = new CygtermStartInfo(session);
                this.Args = cyg.Args;
                this.WorkingDir = cyg.StartingDir;
            }
            else if (session.Proto == ConnectionProtocol.Mintty)
            {
                MinttyStartInfo mintty = new MinttyStartInfo(session);
                this.Args = mintty.Args;
                this.WorkingDir = mintty.StartingDir;
            }
            else if (session.Proto == ConnectionProtocol.VNC)
            {
                VNCStartInfo vnc = new VNCStartInfo(session, this.Executable);
                this.Args = vnc.Args;
                argsToLog = vnc.ArgsForLog;
                this.WorkingDir = vnc.StartingDir;
            }
            else if (session.Proto == ConnectionProtocol.RDP)
            {
                RDPStartInfo rdp = new RDPStartInfo(session, this.Executable);
                this.Args = rdp.Args;
                this.WorkingDir = rdp.StartingDir;
            }
            else if (session.Proto == ConnectionProtocol.WINCMD)
            {
                WCMDStartInfo wcmd = new WCMDStartInfo(session);
                this.Args = wcmd.Args;
                this.WorkingDir = wcmd.StartingDir;
            }
            else if (session.Proto == ConnectionProtocol.PS)
            {
                PSStartInfo ps = new PSStartInfo(session);
                this.Args = ps.Args;
                this.WorkingDir = ps.StartingDir;
            }
            else
            {
                puttyArguments = true;
                this.Args = MakeArgs(session, true);
                argsToLog = MakeArgs(session, false);
            }

            // attempt to parse env vars
            this.Args = this.Args.Contains('%') ? TryParseEnvVars(this.Args) : this.Args;

            if (puttyArguments && !SuperPuTTY.Settings.AllowPlainTextPuttyPasswordArg)
                this.Args = CommandLineOptions.RemoveSensitiveArguments(this.Args);

            Log.InfoFormat("Putty Args: '{0}'", CommandLineOptions.RedactSensitiveArguments(argsToLog ?? this.Args));
        }

        static string MakeArgs(SessionData session, bool includePassword)
        {
            if (!String.IsNullOrEmpty(session.Password) && includePassword && !SuperPuTTY.Settings.AllowPlainTextPuttyPasswordArg)
                Log.Warn("SuperPuTTY blocks the -pw password argument. This setting is in " + dlgFindPutty.GuiOptionsMenuPath + ".");

            string protocol = session.Proto == ConnectionProtocol.SSH2 || session.Proto == ConnectionProtocol.SSHNet
                ? "ssh"
                : session.Proto.ToString().ToLower();
            string args = "-" + protocol + " ";
            args += !String.IsNullOrEmpty(session.Password) && session.Password.Length > 0 && SuperPuTTY.Settings.AllowPlainTextPuttyPasswordArg 
                ? "-pw " + (includePassword ? CommandLineOptions.QuoteArgument(session.Password) : "XXXXX") + " "
                : "";
            args += "-P " + session.Port + " ";
            args += !String.IsNullOrEmpty(session.PuttySession) ? "-load " + CommandLineOptions.QuoteArgument(session.PuttySession) + " " : "";

            string defaults = TryParseEnvVars(SuperPuTTY.Settings.PuttyDefaultParameters ?? String.Empty);
            defaults = SuperPuTTY.Settings.AllowPlainTextPuttyPasswordArg
                ? defaults : CommandLineOptions.RemoveSensitiveArguments(defaults);
            args += defaults + " ";

            //If extra args contains the password, delete it (it's in session.password)
            string extraArgs = CommandLineOptions.RemoveSensitiveArguments(TryParseEnvVars(session.ExtraArgs ?? String.Empty));
            args += !String.IsNullOrEmpty(extraArgs) ? extraArgs + " " : "";
            args += !String.IsNullOrEmpty(session.Username) && session.Username.Length > 0 ? " -l " + CommandLineOptions.QuoteArgument(session.Username) + " " : "";
            args += CommandLineOptions.QuoteArgument(session.Host);

            return args;
        }

        static string TryParseEnvVars(string args)
        {
            string result = args;
            try
            {
                result = regExEnvVars.Replace(
                    args,
                    m =>
                    {
                        string name = m.Value.Trim('%');
                        return Environment.GetEnvironmentVariable(name) ?? m.Value;
                    });
            }
            catch(Exception ex)
            {
                Log.Warn("Could not parse env vars in args", ex);
            }
            return result;
        }

        /// <summary>
        /// Start of standalone putty process
        /// </summary>
        public void StartStandalone()
        {
            string error;
            if (!TryStartStandalone(out error))
                System.Windows.Forms.MessageBox.Show(error, "Unable to start external session",
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
        }

        internal bool TryStartStandalone(out string error, Action<ProcessStartInfo> start = null)
        {
            try
            {
                var startInfo = new ProcessStartInfo { FileName = this.Executable, Arguments = this.Args };
                if (this.WorkingDir != null && Directory.Exists(this.WorkingDir))
                    startInfo.WorkingDirectory = this.WorkingDir;
                if (start != null) start(startInfo);
                else using (Process process = Process.Start(startInfo)) { }
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is IOException ||
                ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                ex is ArgumentException || ex is InvalidOperationException)
            {
                Log.Warn("Could not start external session (" + ex.GetType().Name + ").");
                error = "Unable to start the external client. Check its executable path in " + dlgFindPutty.AdvancedOptionsMenuPath + " and your permission to run it.";
                return false;
            }
        }

        public SessionData Session { get; private set; }

        public string Args { get; private set; }
        public string WorkingDir { get; private set; }
        public string Executable { get; private set; }

    }
}
