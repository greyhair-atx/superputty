using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;

namespace SuperPutty.Data
{
    internal sealed class WorkspaceSessionMerge
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static readonly PropertyInfo[] SessionFields = typeof(SessionData).GetProperties()
            .Where(property => property.IsDefined(typeof(XmlAttributeAttribute)) &&
                property.Name != nameof(SessionData.SessionId) && property.Name != nameof(SessionData.SessionName))
            .ToArray();

        internal enum Resolution { KeepCurrent, UseBackup, KeepBoth }

        internal sealed class Conflict
        {
            internal SessionData Backup { get; }
            public string SessionPath { get; }
            public string ChangedFields { get; }
            public string CopyPath { get; }
            public Resolution Choice { get; set; }

            internal Conflict(SessionData current, SessionData backup, string[] changedFields, string copyPath)
            {
                SessionPath = current.SessionId;
                Backup = backup;
                ChangedFields = String.Join(", ", changedFields);
                CopyPath = copyPath;
            }
        }

        internal sealed class Addition
        {
            internal SessionData Backup { get; }
            internal string Destination { get; }

            internal Addition(SessionData backup, string destination)
            {
                Backup = backup;
                Destination = destination;
            }
        }

        private readonly SortedList<string, SessionData> currentCatalog;
        private readonly Dictionary<string, string> backupKeyNotices;
        internal IReadOnlyList<Conflict> Conflicts { get; }
        internal IReadOnlyList<Addition> Additions { get; }
        internal bool HasChanges => Additions.Count != 0 || Conflicts.Any(conflict => conflict.Choice != Resolution.KeepCurrent);
        internal bool FitsCatalog => currentCatalog.Count + Additions.Count +
            Conflicts.Count(conflict => conflict.Choice == Resolution.KeepBoth) <= SessionStorage.MaximumSessions;

        internal WorkspaceSessionMerge(SortedList<string, SessionData> currentCatalog, SortedList<string, SessionData> backupCatalog,
            Dictionary<string, string> backupKeyNotices)
        {
            this.currentCatalog = currentCatalog;
            this.backupKeyNotices = backupKeyNotices;
            var conflicts = new List<Conflict>();
            var additions = new List<Addition>();
            var currentFolders = FolderPaths(currentCatalog.Keys);
            var reservedSessions = new HashSet<string>(currentCatalog.Keys.Concat(backupCatalog.Keys), Names);
            var reservedFolders = FolderPaths(reservedSessions);
            var relocatedFolders = new Dictionary<string, string>(Names);

            foreach (var backup in backupCatalog.Values)
            {
                string id = backup.SessionId;
                if (currentCatalog.TryGetValue(id, out var current))
                {
                    string[] fields = Differences(current, backup).ToArray();
                    if (fields.Length > 0)
                    {
                        string copy = ReserveCopyPath(current.SessionId, reservedSessions, reservedFolders);
                        reservedSessions.Add(copy);
                        conflicts.Add(new Conflict(current, backup, fields, copy));
                    }
                    continue;
                }

                string destination = id;
                if (currentFolders.Contains(id))
                {
                    destination = ReserveCopyPath(id, reservedSessions, reservedFolders);
                    reservedSessions.Add(destination);
                }
                else
                {
                    for (string folder = SessionData.GetSessionParentId(id); folder != null; folder = SessionData.GetSessionParentId(folder))
                    {
                        if (!currentCatalog.ContainsKey(folder)) continue;
                        if (!relocatedFolders.TryGetValue(folder, out var copy))
                        {
                            copy = ReserveCopyPath(folder, reservedSessions, reservedFolders);
                            reservedFolders.Add(copy);
                            relocatedFolders.Add(folder, copy);
                        }
                        destination = copy + id.Substring(folder.Length);
                        reservedSessions.Add(destination);
                        break;
                    }
                }
                additions.Add(new Addition(backup, destination));
            }

            Conflicts = conflicts.AsReadOnly();
            Additions = additions.AsReadOnly();
        }

        internal static IEnumerable<string> Differences(SessionData current, SessionData backup)
        {
            return SessionFields.Where(field => !Object.Equals(field.GetValue(current), field.GetValue(backup)))
                .Select(field => field.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ??
                    (field.Name == nameof(SessionData.PersistedExtraArgs) ? "Extra Arguments" : field.Name));
        }

        internal IEnumerable<string> SelectedKeyNotices()
        {
            return Additions.Select(addition => addition.Backup)
                .Concat(Conflicts.Where(conflict => conflict.Choice != Resolution.KeepCurrent).Select(conflict => conflict.Backup))
                .Where(session => backupKeyNotices.ContainsKey(session.SessionId))
                .Select(session => backupKeyNotices[session.SessionId]);
        }

        internal byte[] BuildCatalog()
        {
            var merged = new Dictionary<string, SessionData>(currentCatalog, Names);
            foreach (var addition in Additions)
                merged.Add(addition.Destination, AtPath(addition.Backup, addition.Destination));
            foreach (var conflict in Conflicts)
            {
                if (conflict.Choice == Resolution.UseBackup)
                    merged[conflict.SessionPath] = AtPath(conflict.Backup, conflict.SessionPath);
                else if (conflict.Choice == Resolution.KeepBoth)
                    merged.Add(conflict.CopyPath, AtPath(conflict.Backup, conflict.CopyPath));
            }
            if (merged.Count > SessionStorage.MaximumSessions)
                throw new InvalidDataException("The merged catalog exceeds the supported number of sessions.");
            var validated = SuperPuTTY.ValidateSessionCatalog(merged.Values);
            using (var stream = new MemoryStream())
            {
                SessionStorage.WriteCatalog(stream, validated.Values.ToList());
                if (stream.Length > SessionStorage.MaximumLocalCatalogBytes)
                    throw new InvalidDataException("The merged catalog exceeds the supported file size.");
                return stream.ToArray();
            }
        }

        private static SessionData AtPath(SessionData session, string id)
        {
            if (String.Equals(session.SessionId, id, StringComparison.Ordinal)) return session;
            var copy = session.CreateSnapshot();
            copy.SessionId = id;
            copy.SessionName = SessionData.GetSessionNameFromId(id);
            return copy;
        }

        private static HashSet<string> FolderPaths(IEnumerable<string> paths)
        {
            var folders = new HashSet<string>(Names);
            foreach (string id in paths)
                for (string parent = SessionData.GetSessionParentId(id); parent != null && folders.Add(parent); parent = SessionData.GetSessionParentId(parent)) { }
            return folders;
        }

        private static string ReserveCopyPath(string path, HashSet<string> sessions, HashSet<string> folders)
        {
            string prefix = path + " (backup";
            string copy = prefix + ")";
            for (int suffix = 2; sessions.Contains(copy) || folders.Contains(copy); suffix++)
                copy = prefix + " " + suffix.ToString(CultureInfo.InvariantCulture) + ")";
            return copy;
        }
    }
}
