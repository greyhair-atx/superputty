using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using NUnit.Framework;
using SuperPutty.Data;

namespace SuperPuttyUnitTests
{
    public class WorkspaceBackupTests
    {
        private string root;
        private string source;
        private string destination;
        private string archive;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "SuperPutty-Workspace-" + Guid.NewGuid().ToString("N"));
            source = Directory.CreateDirectory(Path.Combine(root, "Source")).FullName;
            destination = Directory.CreateDirectory(Path.Combine(root, "Target")).FullName;
            archive = Path.Combine(root, "Workspace.spbackup");
        }

        [TearDown]
        public void TearDown() { Directory.Delete(root, true); }

        [Test]
        public void PreviewAndRecoveryRoundTripInDifferentWorkspace()
        {
            byte[] original = Catalog(Session("Remove me", "old"), Session("Update me", "old"));
            byte[] incoming = Catalog(Session("Add me", "new"), Session("Update me", "new"));
            File.WriteAllBytes(Sessions(destination), original);
            File.WriteAllText(Preferences(destination), "<Settings><Opacity>0.8</Opacity></Settings>");
            var layouts = Directory.CreateDirectory(Path.Combine(destination, "layouts"));
            string localLayout = Path.Combine(layouts.FullName, "Local.xml");
            File.WriteAllText(localLayout, "local-only");
            CreateBackup(incoming);

            var preview = Preview(archive);
            Assert.That(preview.Details, Does.Contain("Sessions added (1)").And.Contain("Add me")
                .And.Contain("Sessions updated (1)").And.Contain("Update me")
                .And.Contain("Sessions removed (1)").And.Contain("Remove me").And.Contain("missing"));
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(original));
            Assert.That(Directory.Exists(Path.Combine(destination, "Workspace Backups")), Is.False);

            string recovery = WorkspaceBackup.Restore(preview);
            Assert.That(File.Exists(recovery), Is.True);
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(incoming));
            Assert.That(File.ReadAllText(localLayout), Is.EqualTo("local-only"));
            var settings = new XmlDocument();
            settings.Load(Preferences(destination));
            Assert.That(settings.DocumentElement["SettingsFolder"].InnerText, Is.EqualTo(destination));

            var undo = Preview(recovery);
            Assert.That(undo.Changes.Single(change => change.Name == "SessionDocking.xml").Action, Is.EqualTo("Remove"));
            WorkspaceBackup.Restore(undo);
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(original));
            Assert.That(File.Exists(Path.Combine(destination, "SessionDocking.xml")), Is.False);
            Assert.That(File.ReadAllText(localLayout), Is.EqualTo("local-only"));
        }

        [Test]
        public void ChangesAfterPreviewPreventAnyRestoreWrites()
        {
            CreateBackup(Catalog(Session("From backup", "new")));
            var preview = Preview(archive);
            byte[] concurrentEdit = Catalog(Session("Added after preview", "new"));
            File.WriteAllBytes(Sessions(destination), concurrentEdit);

            Assert.Throws<IOException>(() => WorkspaceBackup.Restore(preview));
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(concurrentEdit));
            Assert.That(File.Exists(Preferences(destination)), Is.False);
            Assert.That(Directory.Exists(Path.Combine(destination, "Workspace Backups")), Is.False);
        }

        [Test]
        public void MergeAppliesEachResolutionAndCanUndoWithoutRestoringOtherFiles()
        {
            byte[] original = Catalog(Session("Current only", "current"), Session("Ops/Keep", "current"),
                Session("Ops/Replace", "current"), Session("Ops/Copy", "current"));
            File.WriteAllBytes(Sessions(destination), original);
            const string preferences = "<Settings><Opacity>0.8</Opacity></Settings>";
            File.WriteAllText(Preferences(destination), preferences);
            CreateBackup(Catalog(Session("Backup only", "backup"), Session("ops/keep", "backup"),
                Session("ops/replace", "backup"), Session("ops/copy", "backup")));

            var preview = Preview(archive);
            var conflicts = preview.SessionMerge.Conflicts.ToDictionary(conflict => conflict.SessionPath);
            Assert.That(preview.Details, Does.Contain("Backup only").And.Contain("ops/replace").And.Contain("Current only"));
            Assert.That(conflicts.Keys, Is.EquivalentTo(new[] { "Ops/Keep", "Ops/Replace", "Ops/Copy" }));
            Assert.That(conflicts.Values.All(conflict => conflict.Choice == WorkspaceSessionMerge.Resolution.KeepCurrent), Is.True);
            Assert.That(conflicts.Values.All(conflict => conflict.ChangedFields.Contains("Host")), Is.True);
            conflicts["Ops/Replace"].Choice = WorkspaceSessionMerge.Resolution.UseBackup;
            conflicts["Ops/Copy"].Choice = WorkspaceSessionMerge.Resolution.KeepBoth;
            var merge = preview.BuildSessionMergePlan();
            Assert.That(merge.Changes.Single().Name, Is.EqualTo("Sessions.XML"));
            Assert.That(merge.ChangesOnlySessions, Is.True);
            Assert.That(preview.ChangesOnlySessions, Is.False);
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(original));

            string recovery = WorkspaceBackup.Restore(merge);
            var saved = SessionStorage.ReadCatalog(File.ReadAllBytes(Sessions(destination))).ToDictionary(session => session.SessionId, session => session.Host);
            Assert.That(saved, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["Current only"] = "current", ["Backup only"] = "backup", ["Ops/Keep"] = "current",
                ["Ops/Replace"] = "backup", ["Ops/Copy"] = "current", ["Ops/Copy (backup)"] = "backup"
            }));
            Assert.That(File.ReadAllText(Preferences(destination)), Is.EqualTo(preferences));
            Assert.That(File.Exists(Path.Combine(destination, "SessionDocking.xml")), Is.False);

            WorkspaceBackup.Restore(Preview(recovery));
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(original));
        }

        [Test]
        public void MergeRelocatesSessionAndFolderCollisionsAndReservesIncomingNames()
        {
            File.WriteAllBytes(Sessions(destination), Catalog(Session("Servers", "current"),
                Session("Tools/Existing", "current"), Session("Duplicate", "current")));
            CreateBackup(Catalog(Session("servers/New1", "backup"), Session("servers/New2", "backup"),
                Session("Servers (backup)/Reserved", "backup"), Session("Tools", "backup"),
                Session("Duplicate", "backup"), Session("Duplicate (backup)", "backup")));
            var preview = Preview(archive);
            var merge = preview.SessionMerge;
            Assert.That(merge.Additions.Select(addition => addition.Destination), Is.EquivalentTo(new[]
            {
                "servers (backup 2)/New1", "servers (backup 2)/New2", "Servers (backup)/Reserved", "Tools (backup)", "Duplicate (backup)"
            }));
            Assert.That(merge.Conflicts.Single().CopyPath, Is.EqualTo("Duplicate (backup 2)"));
            merge.Conflicts.Single().Choice = WorkspaceSessionMerge.Resolution.KeepBoth;
            WorkspaceBackup.Restore(preview.BuildSessionMergePlan());
            Assert.That(SessionStorage.ReadCatalog(File.ReadAllBytes(Sessions(destination))).Count, Is.EqualTo(9));
        }

        [Test]
        public void MergeWithKeepCurrentAndNoNewEntriesMakesNoWrites()
        {
            File.WriteAllBytes(Sessions(destination), Catalog(Session("Changed", "current"), Session("Same", "same")));
            CreateBackup(Catalog(Session("Changed", "backup"), Session("same", "same")));
            var preview = Preview(archive);
            Assert.That(preview.SessionMerge.Conflicts.Single().SessionPath, Is.EqualTo("Changed"));
            Assert.That(preview.SessionMerge.HasChanges, Is.False);
            Assert.That(WorkspaceBackup.Restore(preview.BuildSessionMergePlan()), Is.Null);
            Assert.That(Directory.Exists(Path.Combine(destination, "Workspace Backups")), Is.False);
        }

        [Test]
        public void MergeRejectsCatalogEditsMadeAfterThePreview()
        {
            File.WriteAllBytes(Sessions(destination), Catalog(Session("Current", "old")));
            CreateBackup(Catalog(Session("From backup", "new")));
            var merge = Preview(archive).BuildSessionMergePlan();
            byte[] edited = Catalog(Session("Current", "edited"));
            File.WriteAllBytes(Sessions(destination), edited);

            Assert.Throws<IOException>(() => WorkspaceBackup.Restore(merge));
            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(edited));
        }

        [Test]
        public void ExternalCollectionsAreKeptForFullRestoreAndExplainedInThePreview()
        {
            var reference = new SessionData { CollectionLocation = "https://example.invalid/catalog.xml" };
            File.WriteAllBytes(Sessions(destination), Catalog(reference));
            CreateBackup(Catalog(Session("From backup", "new")));
            var preview = Preview(archive);
            Assert.That(preview.SessionMerge, Is.Null);
            Assert.That(preview.MergeUnavailable, Does.Contain("external session collections"));
            Assert.That(preview.HasChanges, Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AnInvalidLayoutBlocksFullRestoreButAllowsSessionMerge(bool invalidBeforeDockPanelValidation)
        {
            const string layout = "layouts/Broken.xml";
            using (var stream = File.Create(archive))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                zip.CreateEntry("SuperPuTTY.Workspace.v1");
                using (var entry = zip.CreateEntry("Sessions.XML").Open())
                    SessionStorage.WriteCatalog(entry, new List<SessionData> { Session("Recover me", "server") });
                using (var entry = new StreamWriter(zip.CreateEntry(layout).Open()))
                    entry.Write(invalidBeforeDockPanelValidation ? "<Invalid/>" : "<DockPanel FormatVersion=\"unsupported\"/>");
            }

            var preview = Preview(archive);
            Assert.That(preview.CanRestoreWorkspace, Is.EqualTo(!invalidBeforeDockPanelValidation));
            int dockPanelChecks = 0;
            preview.ValidateLayouts(_ =>
            {
                dockPanelChecks++;
                throw new FormatException("Unsupported layout version.");
            });
            Assert.That(dockPanelChecks, Is.EqualTo(invalidBeforeDockPanelValidation ? 0 : 1));
            Assert.That(preview.LayoutProblems.Keys, Is.EqualTo(new[] { layout }));
            Assert.That(preview.CanRestoreWorkspace, Is.False);
            Assert.That(preview.SessionMerge.HasChanges, Is.True);
            Assert.Throws<InvalidDataException>(() => WorkspaceBackup.Restore(preview));
            Assert.That(Directory.GetFileSystemEntries(destination), Is.Empty);

            WorkspaceBackup.Restore(preview.BuildSessionMergePlan());
            Assert.That(SessionStorage.ReadCatalog(File.ReadAllBytes(Sessions(destination))).Single().SessionId, Is.EqualTo("Recover me"));
            Assert.That(Directory.Exists(Path.Combine(destination, "layouts")), Is.False);
        }

        [Test]
        public void FailedWriteRollsBackEarlierChangesAndKeepsRecoveryArchive()
        {
            byte[] original = Catalog(Session("Current", "old"));
            File.WriteAllBytes(Sessions(destination), original);
            CreateBackup(Catalog(Session("From backup", "new")));
            var preview = Preview(archive);

            // The session file is the final destination in sort order. Its reader allows
            // revision checks, then prevents replacement after the other files are written.
            using (var locked = new FileStream(Sessions(destination), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Catch<IOException>(() => WorkspaceBackup.Restore(preview));

            Assert.That(File.ReadAllBytes(Sessions(destination)), Is.EqualTo(original));
            Assert.That(File.Exists(Preferences(destination)), Is.False);
            Assert.That(File.Exists(Path.Combine(destination, "SessionDocking.xml")), Is.False);
            Assert.That(Directory.GetFiles(Path.Combine(destination, "Workspace Backups"), "*.spbackup").Length, Is.EqualTo(1));
        }

        [TestCase("layouts/../outside.xml")]
        [TestCase("layouts/CON.xml")]
        [TestCase("sessions.xml")]
        public void PreviewRejectsUnsafeOrDuplicateArchiveNames(string name)
        {
            using (var stream = File.Create(archive))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                zip.CreateEntry("SuperPuTTY.Workspace.v1");
                using (var entry = zip.CreateEntry("Sessions.XML").Open())
                    SessionStorage.WriteCatalog(entry, new List<SessionData>());
                zip.CreateEntry(name);
            }

            Assert.Throws<InvalidDataException>(() => Preview(archive));
            Assert.That(Directory.GetFileSystemEntries(destination), Is.Empty);
        }

        private WorkspaceBackup.RestorePlan Preview(string path)
        {
            return WorkspaceBackup.Preview(path, destination, Preferences(destination));
        }

        private void CreateBackup(byte[] sessions)
        {
            var settings = new XmlDocument();
            settings.LoadXml("<Settings><SettingsFolder/><PuttyExe/><Opacity>0.9</Opacity></Settings>");
            settings.DocumentElement["SettingsFolder"].InnerText = source;
            settings.DocumentElement["PuttyExe"].InnerText = Path.Combine(source, "putty.exe");
            WorkspaceBackup.Create(archive, source, Preferences(source), Encoding.UTF8.GetBytes(settings.OuterXml), sessions,
                Encoding.UTF8.GetBytes("<DockPanel/>"), Encoding.UTF8.GetBytes("<SessionDocking/>"));
        }

        private static SessionData Session(string name, string host) => new SessionData
        {
            SessionId = name, SessionName = SessionData.GetSessionNameFromId(name), Host = host
        };
        private static string Preferences(string folder) => Path.Combine(folder, "SuperPuTTY.settings");
        private static string Sessions(string folder) => Path.Combine(folder, "Sessions.XML");

        private static byte[] Catalog(params SessionData[] sessions)
        {
            using (var stream = new MemoryStream())
            {
                SessionStorage.WriteCatalog(stream, sessions.ToList());
                return stream.ToArray();
            }
        }
    }
}
