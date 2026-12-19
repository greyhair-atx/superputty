using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using SuperPutty.Utils;

namespace SuperPutty.Data
{
    internal static class WorkspaceBackup
    {
        private const string FormatEntry = "SuperPuTTY.Workspace.v1";
        private const string Preferences = "SuperPuTTY.settings";
        private const string Sessions = "Sessions.XML";
        private const string Docking = "SessionDocking.xml";
        private const string LayoutPrefix = "layouts/";
        private const int MaximumFiles = 1024;
        private const int MaximumArchiveBytes = 256 * 1024 * 1024;
        private const int MaximumManifestBytes = 512 * 1024;
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal sealed class RestorePlan
        {
            private readonly SortedDictionary<string, string> layoutProblems;
            internal string Folder { get; }
            internal string PreferencesPath { get; }
            internal IReadOnlyList<Change> Changes { get; }
            internal string Details { get; }
            internal WorkspaceSessionMerge SessionMerge { get; }
            internal string MergeUnavailable { get; }
            internal IReadOnlyDictionary<string, string> LayoutProblems => layoutProblems;
            internal bool CanRestoreWorkspace => layoutProblems.Count == 0;
            internal bool HasChanges => Changes.Any(change => change.HasChanges);
            internal bool ChangesOnlySessions => Changes.All(change => !change.HasChanges || Names.Equals(change.Name, Sessions));

            internal RestorePlan(string folder, string preferencesPath, List<Change> changes, string details,
                WorkspaceSessionMerge sessionMerge = null, string mergeUnavailable = null,
                SortedDictionary<string, string> layoutProblems = null)
            {
                Folder = folder;
                PreferencesPath = preferencesPath;
                Changes = changes.AsReadOnly();
                Details = details;
                SessionMerge = sessionMerge;
                MergeUnavailable = mergeUnavailable;
                this.layoutProblems = layoutProblems ?? new SortedDictionary<string, string>(Names);
            }

            internal void ValidateLayouts(Action<byte[]> validateLayout)
            {
                foreach (var change in Changes.Where(change => change.After != null && IsLayout(change.Name)))
                {
                    // Preview already checked the XML structure and allocation limits.
                    try { LayoutStorage.ValidateDockPanelContent(change.After, validateLayout); }
                    catch (InvalidDataException ex) { layoutProblems[change.Name] = ex.Message; }
                }
            }

            internal RestorePlan BuildSessionMergePlan()
            {
                var sessionFile = Changes.Single(change => Names.Equals(change.Name, Sessions));
                var changes = new List<Change>();
                if (SessionMerge.HasChanges)
                    changes.Add(new Change(sessionFile.Name, sessionFile.Path, sessionFile.Before, SessionMerge.BuildCatalog()));
                return new RestorePlan(Folder, PreferencesPath, changes, String.Empty);
            }
        }

        internal sealed class Change
        {
            internal string Name { get; }
            internal string Path { get; }
            internal byte[] Before { get; }
            internal byte[] After { get; }
            internal string OriginalRevision { get; }
            internal string RestoredRevision { get; }
            internal bool HasChanges => OriginalRevision != RestoredRevision;

            internal Change(string name, string path, byte[] before, byte[] after)
            {
                Name = name;
                Path = path;
                Before = before;
                After = after;
                OriginalRevision = SharedFile.Hash(before);
                RestoredRevision = SharedFile.Hash(after);
            }

            internal string Action => !HasChanges ? "No change" : Before == null ? "Add" : After == null ? "Remove" : "Replace";
        }

        internal static void Create(string archivePath, string folder, string preferencesPath,
            byte[] preferences, byte[] sessions, byte[] autoLayout, byte[] docking)
        {
            if (!Names.Equals(Path.GetExtension(archivePath), ".spbackup"))
                throw new IOException("Choose a filename ending in .spbackup.");
            LayoutStorage.ValidateContent(autoLayout, null);
            var files = new Dictionary<string, byte[]>(Names)
            {
                [Preferences] = preferences,
                [Sessions] = sessions,
                [LayoutData.AutoRestoreLayoutFileName] = autoLayout,
                [Docking] = docking
            };
            string layouts = Path.Combine(folder, "layouts");
            long bytes = files.Values.Sum(content => (long)content.Length);
            CheckBudget(files.Count, bytes);
            EnsureRegularPath(layouts);
            if (Directory.Exists(layouts))
            {
                foreach (string path in LayoutStorage.Discover(layouts))
                {
                    string name = LayoutPrefix + Path.GetFileName(path);
                    byte[] content = ReadNamedLayout(path, EntryLimit(name));
                    if (content == null) continue;
                    bytes += content.Length;
                    CheckBudget(files.Count + 1, bytes);
                    files.Add(name, content);
                }
            }
            foreach (string name in files.Keys)
                if (SharedFile.IsSameDestination(archivePath, Destination(folder, preferencesPath, name)))
                    throw new IOException("Choose an archive outside the files it backs up.");
            WriteArchive(archivePath, files, overwrite: true);
        }

        internal static RestorePlan Preview(string archivePath, string folder, string preferencesPath)
        {
            folder = Path.GetFullPath(folder);
            preferencesPath = Path.GetFullPath(preferencesPath);
            var changes = new List<Change>();
            var details = new StringBuilder();
            var paths = new List<string>();
            var layoutProblems = new SortedDictionary<string, string>(Names);
            WorkspaceSessionMerge sessionMerge = null;
            string mergeUnavailable = null;
            long currentBytes = 0;
            foreach (var file in ReadArchive(archivePath).OrderBy(file => file.Key, Names))
            {
                string name = file.Key;
                byte[] after = file.Value;
                if (IsLayout(name))
                {
                    try
                    {
                        if (after != null) LayoutStorage.ValidateContent(after, null);
                        string layoutDestination = Destination(folder, preferencesPath, name);
                        byte[] layoutBefore = CaptureRestoreFile(archivePath, layoutDestination, name, ref currentBytes, changes.Count);
                        changes.Add(new Change(name, layoutDestination, layoutBefore, after));
                    }
                    catch (Exception ex) when (IsWorkspaceError(ex)) { layoutProblems.Add(name, ex.Message); }
                    continue;
                }

                string destination = Destination(folder, preferencesPath, name);
                byte[] before = CaptureRestoreFile(archivePath, destination, name, ref currentBytes, changes.Count);
                if (Names.Equals(name, Preferences) && after != null)
                {
                    XmlDocument preferences = ReadPreferences(after);
                    foreach (string key in new[] { "PuttyExe", "PscpExe", "MinttyExe", "VNCExe", "RDPExe", "WinSCPExe", "FileZillaExe" })
                    {
                        string path = preferences.DocumentElement[key]?.InnerText;
                        AddPathNotice(paths, key, path);
                    }
                    PortableSettingsProvider.RebaseWorkspaceSettings(preferences, folder);
                    using (var stream = new MemoryStream())
                    {
                        preferences.Save(stream);
                        after = stream.ToArray();
                    }
                    if (after.Length > EntryLimit(name)) throw new InvalidDataException("Restored preferences exceed the supported size.");
                }
                var change = new Change(name, destination, before, after);
                if (Names.Equals(name, Sessions))
                    sessionMerge = DescribeSessions(details, change, paths, out mergeUnavailable);
                if (Names.Equals(name, Docking) && after != null)
                    SessionDockingHistory.ReadSnapshot(after);
                changes.Add(change);
            }
            if (paths.Count > 0) DescribeList(details, "Paths to check", paths);
            return new RestorePlan(folder, preferencesPath, changes, details.ToString(), sessionMerge, mergeUnavailable, layoutProblems);
        }

        private static byte[] CaptureRestoreFile(string archivePath, string destination, string name, ref long currentBytes, int captured)
        {
            if (SharedFile.IsSameDestination(archivePath, destination))
                throw new InvalidDataException("The selected archive is also a restore destination.");
            byte[] before = ReadOptional(destination, EntryLimit(name));
            long total = currentBytes + (before?.Length ?? 0);
            CheckBudget(captured + 1, total);
            currentBytes = total;
            return before;
        }

        internal static string Restore(RestorePlan plan)
        {
            if (!plan.CanRestoreWorkspace)
                throw new InvalidDataException("The workspace restore is blocked by the layouts listed in the preview.");
            var pending = plan.Changes.Where(change => change.HasChanges).OrderBy(change => change.Path, Names)
                .Select(change => new StagedChange(change)).ToList();
            if (pending.Count == 0) return null;
            var locks = new Stack<IDisposable>();
            string recovery = null;
            bool completed = false;
            try
            {
                foreach (var change in plan.Changes.OrderBy(change => change.Path, Names))
                {
                    Destination(plan.Folder, plan.PreferencesPath, change.Name);
                    locks.Push(SharedFile.Lock(change.Path));
                    VerifyRevision(change, change.OriginalRevision);
                }
                foreach (var item in pending) item.Stage();

                string backupFolder = Path.Combine(plan.Folder, "Workspace Backups");
                EnsureRegularPath(backupFolder);
                Directory.CreateDirectory(backupFolder);
                string recoveryPath = Path.Combine(backupFolder,
                    "Before restore " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture) +
                    " " + Guid.NewGuid().ToString("N") + ".spbackup");
                WriteArchive(recoveryPath, pending.ToDictionary(item => item.Change.Name, item => item.Change.Before, Names), overwrite: false);
                recovery = recoveryPath;

                foreach (var item in pending) item.Apply();
                completed = true;
                return recovery;
            }
            catch (Exception ex) when (IsWorkspaceError(ex))
            {
                var rollbackErrors = new List<Exception>();
                foreach (var item in pending.AsEnumerable().Reverse())
                {
                    try { item.RollBack(); }
                    catch (Exception rollbackError) when (IsWorkspaceError(rollbackError)) { rollbackErrors.Add(rollbackError); }
                }
                if (rollbackErrors.Count > 0)
                    throw new IOException("Restore was interrupted and some files could not be put back. The recovery archive is at " +
                        recovery + ". Close other SuperPuTTY windows and use this archive to recover the previous files.",
                        new AggregateException(new[] { ex }.Concat(rollbackErrors)));
                throw;
            }
            finally
            {
                foreach (var item in pending) item.CleanUp(completed);
                while (locks.Count > 0) locks.Pop().Dispose();
            }
        }

        private sealed class StagedChange
        {
            internal Change Change { get; }
            private readonly string incoming;
            private readonly string original;
            private bool applied;

            internal StagedChange(Change change)
            {
                Change = change;
                string prefix = Path.Combine(Path.GetDirectoryName(change.Path), ".workspace-" + Guid.NewGuid().ToString("N"));
                incoming = prefix + ".tmp";
                original = prefix + ".previous";
            }

            internal void Stage()
            {
                if (Change.After == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(Change.Path));
                SharedFile.WriteStaged(incoming, stream => stream.Write(Change.After, 0, Change.After.Length));
            }

            internal void Apply()
            {
                if (Change.After == null)
                {
                    VerifyRevision(Change, Change.OriginalRevision);
                    File.Move(Change.Path, original);
                }
                else SharedFile.Publish(incoming, Change.Path, original, Change.OriginalRevision);
                applied = true;
            }

            internal void RollBack()
            {
                if (!applied) return;
                if (Change.Before == null)
                {
                    VerifyRevision(Change, Change.RestoredRevision);
                    File.Delete(Change.Path);
                }
                else SharedFile.Publish(original, Change.Path, null, Change.RestoredRevision);
                applied = false;
            }

            internal void CleanUp(bool completed)
            {
                DeleteTemporary(incoming);
                if (completed || !applied) DeleteTemporary(original);
            }

            private static void DeleteTemporary(string path)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (IsWorkspaceError(ex))
                {
                    log4net.LogManager.GetLogger(typeof(WorkspaceBackup)).Warn("Could not clean up a workspace restore file.", ex);
                }
            }
        }

        internal static bool IsWorkspaceError(Exception ex)
        {
            return ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
                ex is InvalidOperationException || ex is XmlException || ex is ArgumentException ||
                ex is System.Security.SecurityException || ex is System.Configuration.ConfigurationErrorsException || ex is NotSupportedException;
        }

        private static void VerifyRevision(Change change, string expected)
        {
            if (SharedFile.Hash(ReadOptional(change.Path, EntryLimit(change.Name))) != expected)
                throw new IOException("A workspace file changed after the preview. Open the archive again to review the latest files.\n\n" + change.Path);
        }

        private static WorkspaceSessionMerge DescribeSessions(StringBuilder details, Change change,
            List<string> paths, out string mergeUnavailable)
        {
            mergeUnavailable = null;
            var restored = ReadSessionEntries(change.After, out int incomingCollections);
            if (incomingCollections > 0)
                details.AppendLine("The restored catalog includes external session collections. Their contents are unavailable in this preview.");
            var keyNotices = new Dictionary<string, string>(Names);
            foreach (var session in restored.Values)
            {
                string notice = PathNotice(session.SessionId + " private key", session.PrivateKeyFile);
                if (notice == null) continue;
                paths.Add(notice);
                keyNotices.Add(session.SessionId, notice);
            }

            SortedList<string, SessionData> existing;
            int collections;
            try { existing = ReadSessionEntries(change.Before, out collections); }
            catch (Exception ex) when (IsWorkspaceError(ex))
            {
                details.AppendLine("The existing session catalog could not be compared. Restore will replace the entire catalog.");
                DescribeList(details, "Restored sessions", restored.Keys);
                if (change.After != null) mergeUnavailable = "Merge requires a readable current session catalog.";
                return null;
            }

            var merge = change.After != null && collections == 0 && incomingCollections == 0
                ? new WorkspaceSessionMerge(existing, restored, keyNotices) : null;
            var added = merge == null ? restored.Keys.Except(existing.Keys, Names)
                : merge.Additions.Select(addition => addition.Backup.SessionId);
            var updated = merge == null ? restored.Keys.Where(id => existing.TryGetValue(id, out var old) &&
                WorkspaceSessionMerge.Differences(old, restored[id]).Any())
                : merge.Conflicts.Select(conflict => conflict.Backup.SessionId);
            DescribeList(details, "Sessions added", added, always: true);
            DescribeList(details, "Sessions updated", updated, always: true);
            DescribeList(details, "Sessions removed", existing.Keys.Except(restored.Keys, Names), always: true);
            if (collections > 0 && change.HasChanges)
                details.AppendLine("The session catalog being replaced has " + collections + " external collection reference(s).");
            if (change.After != null && merge == null)
                mergeUnavailable = "Catalogs with external session collections require a full restore.";
            return merge;
        }

        private static SortedList<string, SessionData> ReadSessionEntries(byte[] bytes, out int collections)
        {
            var sessions = bytes == null ? new List<SessionData>() : SessionStorage.ReadCatalog(bytes);
            if (sessions == null || sessions.Count > SessionStorage.MaximumSessions || sessions.Any(session => session == null))
                throw new InvalidDataException("Invalid session catalog.");
            var local = SuperPuTTY.ValidateSessionCatalog(sessions.Where(session => String.IsNullOrEmpty(session.CollectionLocation)));
            collections = sessions.Count - local.Count;
            return local;
        }

        internal static void DescribeList(StringBuilder details, string title, IEnumerable<string> values, bool always = false)
        {
            var items = values.OrderBy(value => value, Names).ToList();
            if (items.Count == 0 && !always) return;
            details.AppendLine(title + " (" + items.Count + ")");
            foreach (string item in items.Take(100)) details.AppendLine("  " + item);
            if (items.Count > 100) details.AppendLine("  … " + (items.Count - 100) + " more");
            details.AppendLine();
        }

        private static void AddPathNotice(List<string> notices, string label, string path)
        {
            string notice = PathNotice(label, path);
            if (notice != null) notices.Add(notice);
        }

        private static string PathNotice(string label, string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            // Archive paths are data. Only probe conventional paths on local drives.
            if (path.Length < 3 || Char.ToUpperInvariant(path[0]) < 'A' || Char.ToUpperInvariant(path[0]) > 'Z' ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                return label + " — verify " + path;
            if (new DriveInfo(path.Substring(0, 3)).DriveType == DriveType.Network)
                return label + " — verify network path " + path;
            return File.Exists(path) ? null : label + " — missing " + path;
        }

        private static XmlDocument ReadPreferences(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
                return PortableSettingsProvider.ReadSettingsDocument(stream);
        }

        private static string Destination(string folder, string preferencesPath, string name)
        {
            if (Names.Equals(name, Preferences)) return Path.GetFullPath(preferencesPath);
            if (IsLayout(name) && name.StartsWith(LayoutPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string layouts = Path.Combine(folder, "layouts");
                EnsureRegularPath(layouts);
                return Path.Combine(layouts, name.Substring(LayoutPrefix.Length));
            }
            if (Names.Equals(name, Sessions)) return Path.Combine(folder, Sessions);
            if (Names.Equals(name, Docking)) return SessionDockingHistory.FilePath(folder);
            return Path.Combine(folder, LayoutData.AutoRestoreLayoutFileName);
        }

        private static bool IsLayout(string name)
        {
            if (Names.Equals(name, LayoutData.AutoRestoreLayoutFileName)) return true;
            if (!name.StartsWith(LayoutPrefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return false;
            return LayoutData.TryValidateName(name.Substring(LayoutPrefix.Length, name.Length - LayoutPrefix.Length - 4), out _);
        }

        private static int EntryLimit(string name)
        {
            if (Names.Equals(name, Preferences)) return PortableSettingsProvider.MaximumSettingsBytes;
            if (Names.Equals(name, Sessions)) return SessionStorage.MaximumLocalCatalogBytes;
            if (Names.Equals(name, Docking)) return SessionDockingHistory.MaximumBytes;
            if (IsLayout(name)) return LayoutStorage.MaximumLayoutBytes;
            throw new InvalidDataException("The archive contains an unsupported workspace filename.");
        }

        private static void CheckBudget(int count, long bytes)
        {
            if (count > MaximumFiles || bytes > MaximumArchiveBytes)
                throw new InvalidDataException("The workspace exceeds the backup size or file-count limit.");
        }

        private static byte[] ReadArchiveEntry(ZipArchiveEntry entry, int limit)
        {
            if (entry.Length > limit) throw new InvalidDataException("A workspace file exceeds its supported size.");
            var data = new byte[(int)entry.Length];
            using (var stream = entry.Open())
            {
                int offset = 0;
                while (offset < data.Length)
                {
                    int read = stream.Read(data, offset, data.Length - offset);
                    if (read == 0) throw new InvalidDataException("A workspace file is incomplete.");
                    offset += read;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("A workspace file exceeds its declared size.");
            }
            return data;
        }

        private static Dictionary<string, byte[]> ReadArchive(string path)
        {
            using (var stream = SharedFile.OpenRead(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                // An incompressible backup can be slightly larger than its contents.
                CheckBudget(0, Math.Max(0, stream.Length - 2 * 1024 * 1024));
                var files = new Dictionary<string, byte[]>(Names);
                var marker = zip.GetEntry(FormatEntry);
                if (marker == null) throw new InvalidDataException("This file is not a supported SuperPuTTY workspace backup.");
                CheckBudget(zip.Entries.Count - 1, 0);
                var manifest = new UTF8Encoding(false, true).GetString(ReadArchiveEntry(marker, MaximumManifestBytes));
                foreach (string name in manifest.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    EntryLimit(name);
                    files.Add(name, null);
                }
                long totalBytes = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry == marker) continue;
                    int limit = EntryLimit(entry.FullName);
                    totalBytes += entry.Length;
                    CheckBudget(files.Count + 1, totalBytes);
                    if (files.ContainsKey(entry.FullName)) throw new InvalidDataException("The workspace backup contains duplicate entries.");
                    files.Add(entry.FullName, ReadArchiveEntry(entry, limit));
                }
                if (files.Count == 0) throw new InvalidDataException("The workspace backup is empty.");
                CheckBudget(files.Count, totalBytes);
                return files;
            }
        }

        private static void WriteArchive(string path, Dictionary<string, byte[]> files, bool overwrite)
        {
            CheckBudget(files.Count, files.Values.Sum(bytes => (long)(bytes?.Length ?? 0)));
            foreach (var file in files)
                if (file.Value?.Length > EntryLimit(file.Key)) throw new InvalidDataException("A workspace file exceeds its supported size.");
            EnsureRegularPath(path);
            byte[] manifest = Encoding.UTF8.GetBytes(String.Join("\n", files.Where(file => file.Value == null).Select(file => file.Key)));
            SharedFile.WriteAtomically(path, stream =>
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    WriteEntry(zip, FormatEntry, manifest);
                    foreach (var file in files)
                        if (file.Value != null) WriteEntry(zip, file.Key, file.Value);
                }
            }, overwrite);
        }

        private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
        {
            using (var entry = zip.CreateEntry(name).Open()) entry.Write(bytes, 0, bytes.Length);
        }

        private static byte[] ReadOptional(string path, int limit)
        {
            EnsureRegularPath(path);
            using (var stream = SharedFile.OpenOptional(path))
                return stream == null ? null : SharedFile.ReadBounded(stream, limit);
        }

        private static byte[] ReadNamedLayout(string path, int limit)
        {
            byte[] primary = ReadOptional(path, limit);
            try
            {
                if (primary != null) return LayoutStorage.ValidateContent(primary, null);
            }
            catch (InvalidDataException)
            {
                byte[] backup = ReadOptional(path + ".bak", limit);
                if (backup == null) throw;
                return LayoutStorage.ValidateContent(backup, null);
            }
            byte[] fallback = ReadOptional(path + ".bak", limit);
            return fallback == null ? null : LayoutStorage.ValidateContent(fallback, null);
        }

        private static void EnsureRegularPath(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Workspace backup and restore cannot follow a redirected file or subfolder: " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
