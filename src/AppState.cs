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

        public AppState(string directory)
        {
            this.directory = directory;
        }

        public string DirectoryPath { get { return directory; } }

        public BackupSettings LoadSettings() { return Read<BackupSettings>("settings.xml") ?? new BackupSettings(); }
        public BackupReport LoadReport() { return Read<BackupReport>("last-run.xml"); }

        public void SaveSettings(BackupSettings settings) { Write("settings.xml", settings); }
        public void SaveReport(BackupReport report) { Write("last-run.xml", report); }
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

        public FileStream TryLock()
        {
            Directory.CreateDirectory(directory);
            try
            {
                return new FileStream(Path.Combine(directory, "operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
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
        public static BackupReport RunManual(AppState state, BackupSettings folders, Action<BackupProgress> progress)
        {
            using (FileStream held = state.TryLock())
            {
                if (held == null) throw new IOException("Резервное копирование уже выполняется.");
                BackupSettings saved = state.LoadSettings();
                BackupReport report = BackupEngine.Run(folders, progress);
                state.SaveReport(report);
                if (report.FoldersBound && saved.Mode == ScheduleMode.Manual)
                {
                    if (!SamePair(saved, folders)) saved.LastSyncUtc = null;
                    saved.Source = folders.Source;
                    saved.Target = folders.Target;
                    saved.TargetRoot = folders.TargetRoot;
                    saved.SourceVolume = folders.SourceVolume;
                    saved.TargetVolume = folders.TargetVolume;
                    if (report.Errors == 0) saved.LastSyncUtc = report.FinishedUtc;
                    state.SaveSettings(saved);
                }
                else if (report.Errors == 0 && SamePair(saved, folders))
                {
                    saved.LastSyncUtc = report.FinishedUtc;
                    state.SaveSettings(saved);
                }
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
                        });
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

        public static void SaveConfiguration(AppState state, BackupSettings settings, string executable)
        {
            using (FileStream held = state.TryLock())
            {
                if (held == null) throw new IOException("Дождитесь окончания копирования и сохраните настройки ещё раз.");
                BackupSettings old = state.LoadSettings();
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
                settings.LastSyncUtc = SamePair(old, settings) ? old.LastSyncUtc : null;
                bool changesSchedule = old.Mode != ScheduleMode.Manual || settings.Mode != ScheduleMode.Manual;
                settings.Revision = settings.Mode == ScheduleMode.Manual ? null : Guid.NewGuid().ToString("N");

                if (changesSchedule) TaskSchedule.Apply(settings, executable);
                try
                {
                    state.SaveSettings(settings);
                }
                catch (Exception saveError)
                {
                    if (changesSchedule)
                    {
                        try { TaskSchedule.Apply(old, executable); }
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
