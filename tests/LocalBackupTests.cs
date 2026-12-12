using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using LocalBackup;

internal static class LocalBackupTests
{
    private static int failures;
    private static int count;

    public static int Main()
    {
        Program.EnableLongPaths();
        Test("First run copies nested files and empty folders", FirstRun);
        Test("Next run adds new files and retains existing copies", NextRun);
        Test("A selected backup parent receives a folder named after the source", SourceNamedDestination);
        Test("Saved settings and successful sync time survive a retry", DashboardSettings);
        Test("Folder totals include nested files and count zero-length files", FolderTotals);
        Test("Progress reports the work and reaches completion", CopyProgress);
        Test("Nested destinations are rejected before copying", NestedDestination);
        Test("A drive root cannot be backed up into itself", RootOverlap);
        Test("Missing destination is not silently recreated", MissingDestination);
        Test("Wrong volume identity is rejected", WrongVolume);
        Test("A locked file can be copied on the next run", LockedFile);
        Test("NTFS files retain named streams", NamedStreams);
        Test("Staging supports a deep folder with a valid destination path", DeepFolder);
        Test("Folder trees longer than the legacy Windows limit are copied", LongPaths);
        Test("Directory collisions are reported and other files are copied", Collision);
        Test("Settings and results survive a restart", Persistence);
        Test("Manual and scheduled work share an exclusive lock", ExclusiveLock);
        Test("Obsolete scheduled commands cannot start a backup", ObsoleteSchedule);
        Test("A scheduled run waits for a manual operation to release its lock", WaitForManual);
        Test("A locked progress file cannot prevent a scheduled backup", LockedProgress);
        Test("Daily trigger uses the next occurrence in local time", DailySchedule);
        Test("Weekly trigger uses the selected weekday", WeeklySchedule);
        Test("One-time trigger keeps the chosen date and time", OneTimeSchedule);
        Test("Existing installations appear as an editable first job", LegacyProfile);
        Test("Editing one profile leaves the other profile intact", SeparateProfiles);
        Test("Scheduled arguments select exactly one profile", ScheduledProfile);
        Test("Profiles cannot mix files in overlapping destinations", OverlappingProfiles);
        Test("A new scheduled job waits for its first settings save", ScheduledFirstSave);
        Test("A job cannot copy another job's output as its own input", DependentProfiles);
        Test("A manual job refuses to copy a folder pair changed in another window", ChangedProfile);
        Test("Changed files replace the active copy and keep only the configured number of versions", RetainedVersions);
        Test("Mirror removes only files tracked by that job", SafeRemoval);
        Test("Mirror leaves the backup intact if scanning or copying fails", RemovalOnFailure);
        Test("SHA-256 detects changes with the same length and date", VerifiedContent);
        Test("A removed file can be recovered from version history", ArchiveRemoval);
        Test("Mirror protects backup edits even with unchanged length and timestamp", EditedBackupNotRemoved);
        Test("Matching timestamps do not let mirror adopt an unrelated file", ExistingDifferentContent);
        Test("A stale editor cannot start a job after its deletion rules changed", StaleRules);
        Test("Damaged tracking data cannot trigger any deletion", DamagedInventory);
        Test("Read-only backup files can be updated", ReadOnlyUpdate);
        Test("Read-only tracked copies can be removed", ReadOnlyDelete);
        Test("Verification detects a changed NTFS named stream", ChangedNamedStream);
        Test("Mirror protects edits to NTFS named streams", ProtectNamedStream);
        Test("History stays bounded even if another file cannot be copied", VersionCapWithErrors);
        Console.WriteLine("{0}/{1} passed", count - failures, count);
        return failures == 0 ? 0 : 1;
    }

    private static void FirstRun(Fixture f)
    {
        Directory.CreateDirectory(Path.Combine(f.Source, "папка", "пустая"));
        File.WriteAllText(Path.Combine(f.Source, "папка", "отчёт.txt"), "данные");
        BackupReport report = BackupEngine.Run(f.Settings, null);
        Equal(1, report.Copied);
        Equal(0, report.Errors);
        Equal("данные", File.ReadAllText(Path.Combine(f.Target, "папка", "отчёт.txt")));
        Equal(true, Directory.Exists(Path.Combine(f.Target, "папка", "пустая")));
    }

    private static void NextRun(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "changed.txt"), "original");
        File.WriteAllText(Path.Combine(f.Source, "removed.txt"), "keep this");
        Equal(2, BackupEngine.Run(f.Settings, null).Copied);
        File.WriteAllText(Path.Combine(f.Source, "changed.txt"), "changed");
        File.Delete(Path.Combine(f.Source, "removed.txt"));
        File.WriteAllText(Path.Combine(f.Source, "added.txt"), "new");
        BackupReport report = BackupEngine.Run(f.Settings, null);
        Equal(1, report.Copied);
        Equal(1, report.Existing);
        Equal(0, report.Errors);
        Equal("original", File.ReadAllText(Path.Combine(f.Target, "changed.txt")));
        Equal("keep this", File.ReadAllText(Path.Combine(f.Target, "removed.txt")));
        Equal("new", File.ReadAllText(Path.Combine(f.Target, "added.txt")));
    }

    private static void LegacyProfile(Fixture f)
    {
        f.State.SaveSettings(f.Settings);
        var profiles = new ProfileStore(f.StatePath);
        AppState legacy = profiles.List().Single();
        Equal<string>(null, legacy.ProfileId);
        Equal(f.Settings.Source, legacy.LoadSettings().Source);
        Equal(f.Settings.Target, legacy.LoadSettings().Target);
        profiles.Save(legacy, new BackupSettings { Name = "Старое задание", Source = f.Source, Target = f.Target }, "Local Backup.exe");
        Equal("Старое задание", f.State.LoadSettings().Name);
        BackupSettings settings = f.State.LoadSettings();
        settings.Mode = ScheduleMode.Weekly;
        settings.Revision = "original";
        f.State.SaveSettings(settings);
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "legacy");
        Equal(0, profiles.RunScheduled(new[] { "--scheduled", "original" }));
        Equal("legacy", File.ReadAllText(Path.Combine(f.Target, "sample.txt")));
    }

    private static void SeparateProfiles(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        AppState music = profiles.NewProfile();
        AppState photos = profiles.NewProfile();
        string photoSource = Directory.CreateDirectory(Path.Combine(f.Source, "photos")).FullName;
        var first = new BackupSettings { Name = "Музыка", Source = f.Source, TargetRoot = f.Target };
        var second = new BackupSettings { Name = "Фото", Source = photoSource, TargetRoot = f.Target };
        profiles.Save(music, first, "Local Backup.exe");
        profiles.Save(photos, second, "Local Backup.exe");
        File.WriteAllText(Path.Combine(photoSource, "image.txt"), "photo");
        Equal(1, BackupJob.RunManual(photos, photos.LoadSettings(), null).Copied);
        first.Name = "Архив музыки";
        first.Rules.DeleteRemoved = true;
        profiles.Save(music, first, "Local Backup.exe");
        var reopened = new ProfileStore(f.StatePath);
        Equal(2, reopened.List().Count);
        Equal("Архив музыки", reopened.Open(music.ProfileId).LoadSettings().Name);
        Equal("Фото", reopened.Open(photos.ProfileId).LoadSettings().Name);
        Equal(true, reopened.Open(music.ProfileId).LoadSettings().Rules.DeleteRemoved);
        Equal(false, reopened.Open(photos.ProfileId).LoadSettings().Rules.DeleteRemoved);
        Equal(1, reopened.Open(photos.ProfileId).LoadReport().Copied);
        Equal<BackupReport>(null, reopened.Open(music.ProfileId).LoadReport());
    }

    private static void ScheduledProfile(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        AppState first = profiles.NewProfile();
        AppState second = profiles.NewProfile();
        string firstTarget = Directory.CreateDirectory(Path.Combine(f.Target, "first")).FullName;
        string secondTarget = Directory.CreateDirectory(Path.Combine(f.Target, "second")).FullName;
        var firstSettings = new BackupSettings { Source = f.Source, Target = firstTarget, Mode = ScheduleMode.Daily, Revision = "first" };
        var secondSettings = new BackupSettings { Source = f.Source, Target = secondTarget, Mode = ScheduleMode.Weekly, Revision = "second" };
        first.SaveSettings(firstSettings);
        second.SaveSettings(secondSettings);
        File.WriteAllText(Path.Combine(f.Source, "example"), "profile");
        XElement definition = TaskSchedule.Definition(secondSettings, @"D:\LocalBackup.exe", "S-1-5-21-1",
            new DateTime(2026, 12, 14), second.ProfileId);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Equal("--scheduled " + second.ProfileId + " second", definition.Descendants(ns + "Arguments").Single().Value);
        Equal(false, TaskSchedule.Name("SID", first.ProfileId) == TaskSchedule.Name("SID", second.ProfileId));
        Equal(3, profiles.RunScheduled(new[] { "--scheduled", "..", "second" }));
        Equal(0, profiles.RunScheduled(new[] { "--scheduled", second.ProfileId, "first" }));
        Equal(false, File.Exists(Path.Combine(secondTarget, "example")));
        Equal(0, profiles.RunScheduled(new[] { "--scheduled", second.ProfileId, "second" }));
        Equal(false, File.Exists(Path.Combine(firstTarget, "example")));
        Equal("profile", File.ReadAllText(Path.Combine(secondTarget, "example")));
    }

    private static void OverlappingProfiles(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        var first = new BackupSettings { Name = "Первое", Source = f.Source, TargetRoot = f.Target };
        var second = new BackupSettings { Name = "Второе", Source = f.Source, TargetRoot = f.Target };
        profiles.Save(profiles.NewProfile(), first, "Local Backup.exe");
        try { profiles.Save(profiles.NewProfile(), second, "Local Backup.exe"); }
        catch (IOException ex)
        {
            Equal(true, ex.Message.Contains("Перво"));
            Equal(1, profiles.List().Count);
            return;
        }
        throw new Exception("Two profiles accepted the same effective destination.");
    }

    private static void ScheduledFirstSave(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        AppState profile = profiles.NewProfile();
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "first save");
        Task<int> run;
        using (var started = new ManualResetEventSlim())
        using (FileStream held = profile.TryLock())
        {
            run = Task.Run(() =>
            {
                started.Set();
                return profiles.RunScheduled(new[] { "--scheduled", profile.ProfileId, "first-save" });
            });
            Equal(true, started.Wait(3000));
            Equal(false, run.Wait(250));
            profile.SaveSettings(new BackupSettings
            {
                Source = f.Source, Target = f.Target, Mode = ScheduleMode.Once, Revision = "first-save"
            });
        }
        Equal(true, run.Wait(5000));
        Equal(0, run.Result);
        Equal("first save", File.ReadAllText(Path.Combine(f.Target, "sample.txt")));
    }

    private static void DependentProfiles(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        profiles.Save(profiles.NewProfile(), new BackupSettings { Name = "Первое", Source = f.Source, TargetRoot = f.Target }, "Local Backup.exe");
        try
        {
            profiles.Save(profiles.NewProfile(), new BackupSettings { Name = "Второе", Source = f.Target, TargetRoot = f.Source }, "Local Backup.exe");
        }
        catch (IOException ex)
        {
            Equal(true, ex.Message.Contains("Перво"));
            Equal(1, profiles.List().Count);
            return;
        }
        throw new Exception("Jobs can feed each other’s backup tree.");
    }

    private static void ChangedProfile(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        AppState profile = profiles.NewProfile();
        var before = new BackupSettings { Name = "Задание", Source = f.Source, TargetRoot = f.Target };
        profiles.Save(profile, before, "Local Backup.exe");
        string other = Directory.CreateDirectory(Path.Combine(f.Target, "elsewhere")).FullName;
        profiles.Save(profile, new BackupSettings { Name = "Задание", Source = f.Source, TargetRoot = other }, "Local Backup.exe");
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "sample");
        try { BackupJob.RunManual(profile, before, null); }
        catch (IOException ex)
        {
            Equal(true, ex.Message.Contains("изменились"));
            Equal<BackupReport>(null, profile.LoadReport());
            return;
        }
        throw new Exception("A stale editor was able to run the wrong folder pair.");
    }

    private static BackupReport RunWithRules(Fixture f, BackupRules options)
    {
        BackupSettings settings = f.State.HasSettings ? f.State.LoadSettings() : f.Settings;
        settings.Name = "Policy fixture";
        settings.Rules = options;
        new ProfileStore(f.StatePath).Save(f.State, settings, "Local Backup.exe");
        return BackupJob.RunManual(f.State, settings, null);
    }

    private static void RetainedVersions(Fixture f)
    {
        var rules = new BackupRules { KeepVersions = true, VersionLimit = 2 };
        string source = Path.Combine(f.Source, "sample.txt");
        string target = Path.Combine(f.Target, "sample.txt");
        File.WriteAllText(source, "aaa");
        Equal(1, RunWithRules(f, rules).Copied);
        for (int i = 1; i <= 3; i++)
        {
            File.WriteAllText(source, new string('b', 3 + i));
            BackupReport result = RunWithRules(f, rules);
            if (result.Errors != 0) throw new Exception(string.Join(Environment.NewLine, result.Details));
            Equal(1, result.Updated);
        }
        Equal("bbbbbb", File.ReadAllText(target));
        string[] oldCopies = Directory.GetFiles(@"\\?\" + BackupHistory.Location(f.Target, f.State.ProfileId), "sample.txt", SearchOption.AllDirectories)
            .Select(File.ReadAllText).OrderBy(text => text.Length).ToArray();
        Equal("bbbb,bbbbb", string.Join(",", oldCopies));
    }

    private static void SafeRemoval(Fixture f)
    {
        string source = Path.Combine(f.Source, "tracked.txt");
        string target = Path.Combine(f.Target, "tracked.txt");
        string unrelated = Path.Combine(f.Target, "foreign.txt");
        File.WriteAllText(source, "tracked");
        File.WriteAllText(unrelated, "user file");
        var rules = new BackupRules { DeleteRemoved = true };
        Equal(1, RunWithRules(f, rules).Copied);
        File.Delete(source);
        Equal(1, RunWithRules(f, rules).Deleted);
        Equal(false, File.Exists(target));
        Equal("user file", File.ReadAllText(unrelated));
    }

    private static void RemovalOnFailure(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string missing = Path.Combine(f.Source, "tracked.txt");
        File.WriteAllText(missing, "tracked");
        Equal(1, RunWithRules(f, rules).Copied);
        File.Delete(missing);
        using (var locked = File.Open(Path.Combine(f.Source, "locked.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            BackupReport result = RunWithRules(f, rules);
            Equal(true, result.Errors > 0);
            Equal(0, result.Deleted);
        }
        Equal(true, File.Exists(Path.Combine(f.Target, "tracked.txt")));
    }

    private static void VerifiedContent(Fixture f)
    {
        var rules = new BackupRules { UpdateChanged = true, VerifyContents = true };
        string source = Path.Combine(f.Source, "sample.txt");
        File.WriteAllText(source, "AAA");
        Equal(1, RunWithRules(f, rules).Copied);
        string target = Path.Combine(f.Target, "sample.txt");
        DateTime sameTime = File.GetLastWriteTimeUtc(target);
        File.WriteAllText(source, "BBB");
        File.SetLastWriteTimeUtc(source, sameTime);
        BackupReport result = RunWithRules(f, rules);
        if (result.Errors != 0) throw new Exception(string.Join(Environment.NewLine, result.Details));
        Equal(1, result.Updated);
        Equal("BBB", File.ReadAllText(target));
    }

    private static void ArchiveRemoval(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true, KeepVersions = true };
        string source = Path.Combine(f.Source, "sample.txt");
        File.WriteAllText(source, "recoverable");
        Equal(1, RunWithRules(f, rules).Copied);
        File.Delete(source);
        Equal(1, RunWithRules(f, rules).Deleted);
        Equal(false, File.Exists(Path.Combine(f.Target, "sample.txt")));
        string archived = Directory.GetFiles(@"\\?\" + BackupHistory.Location(f.Target, f.State.ProfileId), "sample.txt", SearchOption.AllDirectories).Single();
        Equal("recoverable", File.ReadAllText(archived));
    }

    private static void EditedBackupNotRemoved(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string source = Path.Combine(f.Source, "sample.txt");
        string target = Path.Combine(f.Target, "sample.txt");
        File.WriteAllText(source, "AAAA");
        Equal(1, RunWithRules(f, rules).Copied);
        DateTime sameTime = File.GetLastWriteTimeUtc(target);
        File.WriteAllText(target, "BBBB");
        File.SetLastWriteTimeUtc(target, sameTime);
        File.Delete(source);
        Equal(0, RunWithRules(f, rules).Deleted);
        Equal("BBBB", File.ReadAllText(target));
    }

    private static void ExistingDifferentContent(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string source = Path.Combine(f.Source, "sample.txt");
        string target = Path.Combine(f.Target, "sample.txt");
        File.WriteAllText(source, "AAAA");
        File.WriteAllText(target, "BBBB");
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        Equal(1, RunWithRules(f, rules).Existing);
        File.Delete(source);
        Equal(0, RunWithRules(f, rules).Deleted);
        Equal("BBBB", File.ReadAllText(target));
    }

    private static void StaleRules(Fixture f)
    {
        var profiles = new ProfileStore(f.StatePath);
        f.Settings.Name = "Задание";
        profiles.Save(f.State, f.Settings, "Local Backup.exe");
        BackupSettings updated = f.State.LoadSettings();
        updated.Rules.DeleteRemoved = true;
        profiles.Save(f.State, updated, "Local Backup.exe");
        try { BackupJob.RunManual(f.State, f.Settings, null); }
        catch (IOException ex)
        {
            Equal(true, ex.Message.Contains("изменились"));
            return;
        }
        throw new Exception("Stale settings unexpectedly started a different policy.");
    }

    private static void DamagedInventory(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string source = Path.Combine(f.Source, "sample.txt");
        string target = Path.Combine(f.Target, "sample.txt");
        File.WriteAllText(source, "tracked");
        Equal(1, RunWithRules(f, rules).Copied);
        BackupInventory inventory = f.State.LoadInventory();
        inventory.Files.Add(new TrackedFile { RelativePath = @"..\bad.txt", Digest = inventory.Files[0].Digest });
        f.State.SaveInventory(inventory);
        File.Delete(source);
        BackupReport result = RunWithRules(f, rules);
        Equal(0, result.Deleted);
        Equal(true, result.DeletionSkipped);
        Equal("tracked", File.ReadAllText(target));
    }

    private static void ReadOnlyUpdate(Fixture f)
    {
        var rules = new BackupRules { UpdateChanged = true };
        string source = Path.Combine(f.Source, "readonly.txt");
        string target = Path.Combine(f.Target, "readonly.txt");
        try
        {
            File.WriteAllText(source, "old");
            File.SetAttributes(source, FileAttributes.ReadOnly);
            Equal(1, RunWithRules(f, rules).Copied);
            File.SetAttributes(source, FileAttributes.Normal);
            File.WriteAllText(source, "new contents");
            Equal(1, RunWithRules(f, rules).Updated);
            Equal("new contents", File.ReadAllText(target));
        }
        finally
        {
            if (File.Exists(source)) File.SetAttributes(source, FileAttributes.Normal);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    private static void ReadOnlyDelete(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string source = Path.Combine(f.Source, "readonly.txt");
        string target = Path.Combine(f.Target, "readonly.txt");
        try
        {
            File.WriteAllText(source, "old");
            File.SetAttributes(source, FileAttributes.ReadOnly);
            Equal(1, RunWithRules(f, rules).Copied);
            File.SetAttributes(source, FileAttributes.Normal);
            File.Delete(source);
            Equal(1, RunWithRules(f, rules).Deleted);
            Equal(false, File.Exists(target));
        }
        finally
        {
            if (File.Exists(source)) File.SetAttributes(source, FileAttributes.Normal);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    private static void ChangedNamedStream(Fixture f)
    {
        var rules = new BackupRules { UpdateChanged = true, VerifyContents = true };
        string source = Path.Combine(f.Source, "sample.txt");
        File.WriteAllText(source, "same");
        using (var stream = OpenNamedStream(source, true))
        using (var writer = new StreamWriter(stream)) writer.Write("first");
        Equal(1, RunWithRules(f, rules).Copied);
        using (var stream = OpenNamedStream(source, true))
        using (var writer = new StreamWriter(stream)) writer.Write("second");
        Equal(1, RunWithRules(f, rules).Updated);
        using (var stream = OpenNamedStream(Path.Combine(f.Target, "sample.txt"), false))
        using (var reader = new StreamReader(stream)) Equal("second", reader.ReadToEnd());
    }

    private static void ProtectNamedStream(Fixture f)
    {
        var rules = new BackupRules { DeleteRemoved = true };
        string source = Path.Combine(f.Source, "sample.txt");
        string target = Path.Combine(f.Target, "sample.txt");
        File.WriteAllText(source, "same");
        Equal(1, RunWithRules(f, rules).Copied);
        using (var stream = OpenNamedStream(target, true))
        using (var writer = new StreamWriter(stream)) writer.Write("backup-only data");
        File.Delete(source);
        Equal(0, RunWithRules(f, rules).Deleted);
        Equal(true, File.Exists(target));
    }

    private static void VersionCapWithErrors(Fixture f)
    {
        var rules = new BackupRules { KeepVersions = true, VersionLimit = 1 };
        string source = Path.Combine(f.Source, "sample.txt");
        File.WriteAllText(source, "original");
        Equal(1, RunWithRules(f, rules).Copied);
        using (var locked = File.Open(Path.Combine(f.Source, "locked.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            File.WriteAllText(source, "updated once");
            Equal(1, RunWithRules(f, rules).Updated);
            File.WriteAllText(source, "updated a second time");
            BackupReport result = RunWithRules(f, rules);
            Equal(1, result.Updated);
            Equal(1, result.Errors);
        }
        string path = Directory.GetFiles(@"\\?\" + BackupHistory.Location(f.Target, f.State.ProfileId),
            "sample.txt", SearchOption.AllDirectories).Single();
        Equal("updated once", File.ReadAllText(path));
    }

    private static void NestedDestination(Fixture f)
    {
        f.Settings.Target = Directory.CreateDirectory(Path.Combine(f.Source, "nested")).FullName;
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "sample");
        Equal(1, BackupEngine.Run(f.Settings, null).Errors);
        Equal(0, Directory.GetFileSystemEntries(f.Settings.Target).Length);
    }

    private static void RootOverlap(Fixture f)
    {
        f.Settings.Source = Path.GetPathRoot(f.Source);
        f.Settings.TargetRoot = f.Target;
        try { BackupEngine.BindFolders(f.Settings); }
        catch (IOException ex)
        {
            Equal(true, ex.Message.Contains("внутри другой"));
            return;
        }
        throw new Exception("A same-volume target was accepted for a drive root.");
    }

    private static void SourceNamedDestination(Fixture f)
    {
        string music = Directory.CreateDirectory(Path.Combine(f.Source, "Music")).FullName;
        f.Settings.Source = music;
        f.Settings.TargetRoot = f.Target;
        File.WriteAllText(Path.Combine(music, "track.txt"), "music");
        Equal(1, BackupEngine.Run(f.Settings, null).Copied);
        Equal(Path.Combine(f.Target, "Music"), f.Settings.Target);
        Equal("music", File.ReadAllText(Path.Combine(f.Target, "Music", "track.txt")));
        Equal(false, File.Exists(Path.Combine(f.Target, "track.txt")));
        Equal(1, BackupEngine.Run(f.Settings, null).Existing);
    }

    private static void DashboardSettings(Fixture f)
    {
        f.Settings.TargetRoot = f.Target;
        f.Settings.Name = "Архив";
        new ProfileStore(f.StatePath).Save(f.State, f.Settings, "Local Backup.exe");
        string item = Path.Combine(f.Source, "file.txt");
        File.WriteAllText(item, "file");
        Equal(1, BackupJob.RunManual(f.State, f.Settings, null).Copied);
        BackupSettings saved = f.State.LoadSettings();
        Equal(f.Target, saved.TargetRoot);
        Equal(Path.Combine(f.Target, "source"), saved.Target);
        Equal(true, saved.LastSyncUtc.HasValue);
        string locked = Path.Combine(f.Source, "locked.bin");
        using (var stream = File.Open(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Equal(1, BackupJob.RunManual(f.State, f.Settings, null).Errors);
        Equal(saved.LastSyncUtc, f.State.LoadSettings().LastSyncUtc);
    }

    private static void FolderTotals(Fixture f)
    {
        string nested = Directory.CreateDirectory(Path.Combine(f.Source, "sub")).FullName;
        File.WriteAllBytes(Path.Combine(nested, "nested.bin"), new byte[128]);
        File.WriteAllBytes(Path.Combine(f.Source, "empty.bin"), new byte[0]);
        FolderTotals totals = BackupEngine.Measure(f.Source);
        Equal(2L, totals.Files);
        Equal(128L, totals.Bytes);
        Equal(0, totals.Errors);
    }

    private static void CopyProgress(Fixture f)
    {
        File.WriteAllBytes(Path.Combine(f.Source, "large.bin"), new byte[4 * 1024 * 1024]);
        File.WriteAllBytes(Path.Combine(f.Source, "empty.bin"), new byte[0]);
        var updates = new System.Collections.Generic.List<BackupProgress>();
        Equal(2, BackupEngine.Run(f.Settings, updates.Add).Copied);
        Equal(true, updates.First().Scanning);
        Equal(true, updates.Any(p => !p.Scanning && p.Percent > 0 && p.Percent < 100));
        Equal(100, updates.Last().Percent);
        Equal(2L, updates.Last().TotalFiles);
    }

    private static void MissingDestination(Fixture f)
    {
        Directory.Delete(f.Target);
        Equal(1, BackupEngine.Run(f.Settings, null).Errors);
        Equal(false, Directory.Exists(f.Target));
    }

    private static void WrongVolume(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "sample");
        f.Settings.TargetVolume = @"\\?\Volume{00000000-0000-0000-0000-000000000000}\";
        Equal(1, BackupEngine.Run(f.Settings, null).Errors);
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
    }

    private static void LockedFile(Fixture f)
    {
        string source = Path.Combine(f.Source, "locked.bin");
        File.WriteAllText(source, "contents");
        using (FileStream held = File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Equal(1, BackupEngine.Run(f.Settings, null).Errors);
            Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        }
        Equal(1, BackupEngine.Run(f.Settings, null).Copied);
        Equal("contents", File.ReadAllText(Path.Combine(f.Target, "locked.bin")));
    }

    private static void Collision(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "conflict"), "file");
        Directory.CreateDirectory(Path.Combine(f.Target, "conflict"));
        File.WriteAllText(Path.Combine(f.Source, "safe.txt"), "safe");
        BackupReport report = BackupEngine.Run(f.Settings, null);
        Equal(1, report.Errors);
        Equal(1, report.Copied);
        Equal(true, Directory.Exists(Path.Combine(f.Target, "conflict")));
    }

    private static void NamedStreams(Fixture f)
    {
        string source = Path.Combine(f.Source, "sample.txt");
        File.WriteAllText(source, "primary");
        using (var stream = OpenNamedStream(source, true))
        using (var writer = new StreamWriter(stream)) writer.Write("named data");
        Equal(1, BackupEngine.Run(f.Settings, progress => { }).Copied);
        string target = Path.Combine(f.Target, "sample.txt");
        Equal("primary", File.ReadAllText(target));
        using (var stream = OpenNamedStream(target, false))
        using (var reader = new StreamReader(stream)) Equal("named data", reader.ReadToEnd());
    }

    private static void DeepFolder(Fixture f)
    {
        string part = new string('a', 225 - f.Target.Length - 1);
        string folder = Directory.CreateDirectory(Path.Combine(f.Source, part)).FullName;
        const string name = "sample.txt";
        File.WriteAllText(Path.Combine(folder, name), "deep file");
        BackupReport report = BackupEngine.Run(f.Settings, null);
        if (report.Errors != 0) throw new Exception(string.Join(Environment.NewLine, report.Details));
        Equal(1, report.Copied);
        Equal("deep file", File.ReadAllText(Path.Combine(f.Target, part, name)));
    }

    private static void LongPaths(Fixture f)
    {
        const string prefix = @"\\?\";
        string part = new string('b', 140);
        string relative = Path.Combine(part, new string('c', 140), "sample.txt");
        string source = Path.Combine(f.Source, relative);
        string destination = Path.Combine(f.Target, relative);
        Directory.CreateDirectory(prefix + Path.GetDirectoryName(source));
        File.WriteAllText(prefix + source, "long file path");
        BackupReport report = BackupEngine.Run(f.Settings, null);
        if (report.Errors != 0) throw new Exception(string.Join(Environment.NewLine, report.Details));
        Equal(1, report.Copied);
        Equal("long file path", File.ReadAllText(prefix + destination));
        Equal(1, BackupEngine.Run(f.Settings, null).Existing);
    }

    private static FileStream OpenNamedStream(string path, bool write)
    {
        uint access = write ? 0x40000000u : 0x80000000u;
        SafeFileHandle handle = CreateFile(path + ":localbackup-test", access, 0, IntPtr.Zero, write ? 2u : 3u, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new System.ComponentModel.Win32Exception(error);
        }
        return new FileStream(handle, write ? FileAccess.Write : FileAccess.Read);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    private static void Persistence(Fixture f)
    {
        f.Settings.Mode = ScheduleMode.Weekly;
        f.Settings.Day = DayOfWeek.Friday;
        f.Settings.MinuteOfDay = 9 * 60 + 5;
        f.State.SaveSettings(f.Settings);
        Equal(f.Source, f.State.LoadSettings().Source);
        Equal(ScheduleMode.Weekly, f.State.LoadSettings().Mode);
        Equal(DayOfWeek.Friday, f.State.LoadSettings().Day);
        Equal(545, f.State.LoadSettings().MinuteOfDay);
        File.WriteAllText(Path.Combine(f.Source, "one"), "one");
        f.State.SaveReport(BackupEngine.Run(f.Settings, null));
        File.WriteAllText(Path.Combine(f.Source, "two"), "two");
        File.WriteAllText(Path.Combine(f.Source, "three"), "three");
        f.State.SaveReport(BackupEngine.Run(f.Settings, null));
        AppState reopened = new AppState(f.StatePath);
        Equal(2, reopened.LoadReport().Copied);
        Equal(1, reopened.LoadReport().Existing);
    }

    private static void ExclusiveLock(Fixture f)
    {
        using (FileStream first = f.State.TryLock())
        {
            Equal(true, first != null);
            Equal<FileStream>(null, new AppState(f.StatePath).TryLock());
        }
        using (FileStream next = f.State.TryLock())
            Equal(true, next != null);
    }

    private static void ObsoleteSchedule(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "one"), "one");
        f.Settings.Mode = ScheduleMode.Daily;
        f.Settings.Revision = "current";
        f.State.SaveSettings(f.Settings);
        Equal(0, BackupJob.RunScheduled(f.State, "old"));
        Equal(false, File.Exists(Path.Combine(f.Target, "one")));
        Equal(0, BackupJob.RunScheduled(f.State, "current"));
        Equal(true, File.Exists(Path.Combine(f.Target, "one")));
        Equal(1, f.State.LoadReport().Copied);
    }

    private static void WaitForManual(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "queued.txt"), "queued");
        f.Settings.Mode = ScheduleMode.Once;
        f.Settings.Revision = "queued";
        f.State.SaveSettings(f.Settings);
        Task<int> run;
        using (var started = new ManualResetEventSlim())
        using (FileStream held = f.State.TryLock())
        {
            run = Task.Run(() =>
            {
                started.Set();
                return BackupJob.RunScheduled(f.State, "queued");
            });
            Equal(true, started.Wait(3000));
            Equal(false, run.Wait(250));
        }
        Equal(true, run.Wait(5000));
        Equal(0, run.Result);
        Equal("queued", File.ReadAllText(Path.Combine(f.Target, "queued.txt")));
    }

    private static void LockedProgress(Fixture f)
    {
        File.WriteAllText(Path.Combine(f.Source, "sample.txt"), "via schedule");
        f.Settings.Mode = ScheduleMode.Daily;
        f.Settings.Revision = "scheduled";
        f.State.SaveSettings(f.Settings);
        f.State.SaveProgress(new BackupProgress());
        using (File.Open(Path.Combine(f.StatePath, "progress.xml"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Equal(0, BackupJob.RunScheduled(f.State, "scheduled"));
        Equal(1, f.State.LoadReport().Copied);
        Equal(true, f.State.LoadSettings().LastSyncUtc.HasValue);
    }

    private static void DailySchedule(Fixture f)
    {
        f.Settings.Mode = ScheduleMode.Daily;
        f.Settings.MinuteOfDay = 8 * 60 + 30;
        f.Settings.Revision = "test-revision";
        string executable = @"D:\Apps & Tools\Local Backup.exe";
        XElement xml = TaskSchedule.Definition(f.Settings, executable, "S-1-5-21-1", new DateTime(2026, 12, 14, 9, 0, 0));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Equal("2026-12-15T08:30:00", xml.Element(ns + "Triggers").Element(ns + "CalendarTrigger").Element(ns + "StartBoundary").Value);
        Equal("1", xml.Descendants(ns + "DaysInterval").Single().Value);
        Equal(executable, xml.Descendants(ns + "Command").Single().Value);
        Equal("--scheduled test-revision", xml.Descendants(ns + "Arguments").Single().Value);
    }

    private static void WeeklySchedule(Fixture f)
    {
        f.Settings.Mode = ScheduleMode.Weekly;
        f.Settings.Day = DayOfWeek.Monday;
        f.Settings.MinuteOfDay = 16 * 60;
        XElement xml = TaskSchedule.Definition(f.Settings, @"D:\LocalBackup.exe", "S-1-5-21-1", new DateTime(2026, 12, 14, 17, 0, 0));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Equal("2026-12-21T16:00:00", xml.Descendants(ns + "StartBoundary").Single().Value);
        Equal("1", xml.Descendants(ns + "WeeksInterval").Single().Value);
        Equal("Monday", xml.Descendants(ns + "DaysOfWeek").Single().Elements().Single().Name.LocalName);
    }

    private static void OneTimeSchedule(Fixture f)
    {
        f.Settings.Mode = ScheduleMode.Once;
        f.Settings.Date = new DateTime(2026, 12, 19);
        f.Settings.MinuteOfDay = 9 * 60 + 15;
        XElement xml = TaskSchedule.Definition(f.Settings, @"D:\LocalBackup.exe", "S-1-5-21-1", new DateTime(2026, 12, 14));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Equal("2026-12-19T09:15:00", xml.Descendants(ns + "TimeTrigger").Single().Element(ns + "StartBoundary").Value);
        Equal(false, xml.Descendants(ns + "CalendarTrigger").Any());
    }

    private static void Test(string name, Action<Fixture> run)
    {
        count++;
        string temp = Path.GetFullPath(Path.GetTempPath());
        string root = Path.Combine(temp, "LocalBackup-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            run(new Fixture(root));
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FAIL  " + name + " — " + ex);
        }
        finally
        {
            if (Directory.Exists(root) && string.Equals(Path.GetDirectoryName(root).TrimEnd('\\'), temp.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(@"\\?\" + root, true);
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!object.Equals(expected, actual))
            throw new Exception(string.Format("Expected [{0}], got [{1}]", expected, actual));
    }

    private sealed class Fixture
    {
        public readonly string Source, Target, StatePath;
        public readonly BackupSettings Settings;
        public readonly AppState State;

        public Fixture(string root)
        {
            Source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            Target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            StatePath = Path.Combine(root, "state");
            State = new AppState(StatePath);
            Settings = new BackupSettings { Source = Source, Target = Target };
        }
    }
}
