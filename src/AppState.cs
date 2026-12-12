using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Xml.Serialization;

namespace LocalBackup
{
    internal sealed class AppState
    {
        private readonly string directory;

        public AppState(string directory, string profileId = null)
        {
            this.directory = directory;
            ProfileId = profileId;
        }

        public string DirectoryPath { get { return directory; } }
        public string ProfileId { get; private set; }
        public bool HasSettings { get { return File.Exists(Path.Combine(directory, "settings.xml")); } }

        public BackupSettings LoadSettings() { return Read<BackupSettings>("settings.xml") ?? new BackupSettings(); }
        public BackupReport LoadReport() { return Read<BackupReport>("last-run.xml"); }
        public BackupInventory LoadInventory() { return Read<BackupInventory>("inventory.xml"); }

        public void SaveSettings(BackupSettings settings) { Write("settings.xml", settings); }
        public void SaveReport(BackupReport report) { Write("last-run.xml", report); }
        public void SaveInventory(BackupInventory inventory) { Write("inventory.xml", inventory); }
        public void SaveProgress(BackupProgress progress) { Write("progress.xml", progress); }
        public void ClearProgress() { File.Delete(Path.Combine(directory, "progress.xml")); }

        public BackupProgress LoadProgress()
        {
            BackupProgress progress = Read<BackupProgress>("progress.xml");
            if (progress == null) return null;
            try
            {
                using (Process worker = Process.GetProcessById(progress.WorkerId))
                    return worker.StartTime.ToUniversalTime() == progress.WorkerStartedUtc ? progress : null;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        public FileStream TryLock(string lockName = "operation.lock")
        {
            Directory.CreateDirectory(directory);
            try
            {
                return new FileStream(Path.Combine(directory, lockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                if (ex.HResult == unchecked((int)0x80070020) || ex.HResult == unchecked((int)0x80070021))
                    return null;
                throw;
            }
        }

        private T Read<T>(string name) where T : class
        {
            try
            {
                using (var stream = new FileStream(Path.Combine(directory, name), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    return (T)new XmlSerializer(typeof(T)).Deserialize(stream);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private void Write<T>(string name, T data)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new XmlSerializer(typeof(T)).Serialize(stream, data);
                    stream.Flush(true);
                }

                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    internal static class BackupJob
    {
        public static BackupReport RunManual(AppState state, BackupSettings expected, Action<BackupProgress> progress)
        {
            using (FileStream held = state.TryLock())
            {
                if (held == null) throw new IOException("Резервное копирование уже выполняется.");
                BackupSettings saved = state.LoadSettings();
                if (!SamePair(saved, expected) || !(saved.Rules ?? new BackupRules()).SameAs(expected.Rules ?? new BackupRules()))
                    throw new IOException("Настройки задания изменились в другом окне. Откройте задание заново перед запуском.");
                BackupReport report = BackupEngine.Run(saved, progress, state);
                if (report.Errors == 0)
                {
                    saved.LastSyncUtc = report.FinishedUtc;
                    state.SaveSettings(saved);
                }
                state.SaveReport(report);
                return report;
            }
        }

        public static int RunScheduled(AppState state, string revision)
        {
            FileStream held = state.TryLock();
            while (held == null)
            {
                Thread.Sleep(500);
                held = state.TryLock();
            }

            using (held)
            {
                BackupSettings settings = state.LoadSettings();
                if (settings.Mode == ScheduleMode.Manual || string.IsNullOrEmpty(revision) || settings.Revision != revision) return 0;
                try
                {
                    var throttle = Stopwatch.StartNew();
                    using (Process worker = Process.GetCurrentProcess())
                    {
                        int id = worker.Id;
                        DateTime started = worker.StartTime.ToUniversalTime();
                        BackupReport report = BackupEngine.Run(settings, progress =>
                        {
                            if (!progress.Scanning && progress.Percent < 100 && throttle.ElapsedMilliseconds < 600) return;
                            throttle.Restart();
                            progress.WorkerId = id;
                            progress.WorkerStartedUtc = started;
                            try { state.SaveProgress(progress); }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }, state);
                        report.Scheduled = true;
                        if (report.Errors == 0)
                        {
                            settings.LastSyncUtc = report.FinishedUtc;
                            state.SaveSettings(settings);
                        }
                        state.SaveReport(report);
                        return report.Errors == 0 ? 0 : 1;
                    }
                }
                finally
                {
                    try { state.ClearProgress(); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        public static void SaveConfiguration(AppState state, BackupSettings settings, string executable, Action<BackupSettings> validate = null)
        {
            using (FileStream held = state.TryLock())
            {
                if (held == null) throw new IOException("Дождитесь окончания копирования и сохраните настройки ещё раз.");
                BackupSettings old = state.LoadSettings();
                if (settings.Rules == null) settings.Rules = new BackupRules();
                settings.Rules.Validate();
                bool disabling = old.Mode != ScheduleMode.Manual && settings.Mode == ScheduleMode.Manual &&
                    (settings.TargetRoot == null) == (old.TargetRoot == null) &&
                    SamePath(settings.Source, old.Source) && SamePath(settings.TargetRoot ?? settings.Target, old.TargetRoot ?? old.Target);
                if (disabling)
                {
                    settings.Source = old.Source;
                    settings.Target = old.Target;
                    settings.TargetRoot = old.TargetRoot;
                    settings.SourceVolume = old.SourceVolume;
                    settings.TargetVolume = old.TargetVolume;
                }
                else
                    BackupEngine.BindFolders(settings);
                if (validate != null && !disabling) validate(settings);
                settings.LastSyncUtc = SamePair(old, settings) ? old.LastSyncUtc : null;
                bool expiredOnce = old.Mode == ScheduleMode.Once && settings.Mode == ScheduleMode.Once &&
                    old.Date.Date == settings.Date.Date && old.MinuteOfDay == settings.MinuteOfDay &&
                    TaskSchedule.NextOccurrence(settings, DateTime.Now) <= DateTime.Now;
                bool changesSchedule = !expiredOnce && (old.Mode != ScheduleMode.Manual || settings.Mode != ScheduleMode.Manual);
                settings.Revision = expiredOnce ? old.Revision : settings.Mode == ScheduleMode.Manual ? null : Guid.NewGuid().ToString("N");

                if (changesSchedule) TaskSchedule.Apply(settings, executable, state.ProfileId);
                try
                {
                    state.SaveSettings(settings);
                }
                catch (Exception saveError)
                {
                    if (changesSchedule)
                    {
                        try { TaskSchedule.Apply(old, executable, state.ProfileId); }
                        catch (Exception rollbackError)
                        {
                            throw new IOException("Не удалось сохранить настройки и восстановить расписание. " +
                                saveError.Message + " " + rollbackError.Message, saveError);
                        }
                    }
                    throw;
                }
            }
        }

        private static bool SamePair(BackupSettings first, BackupSettings second)
        {
            return SamePath(first.Source, second.Source) && SamePath(first.Target, second.Target) &&
                SamePath(first.SourceVolume, second.SourceVolume) && SamePath(first.TargetVolume, second.TargetVolume);
        }

        private static bool SamePath(string first, string second)
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }
}
