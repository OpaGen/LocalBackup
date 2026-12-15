using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LocalBackup
{
    public enum ScheduleMode { Manual, Daily, Weekly, Once }

    public sealed class BackupSettings
    {
        public string Name { get; set; }
        public BackupRules Rules { get; set; }
        public string Source { get; set; }
        public string Target { get; set; }
        public string TargetRoot { get; set; }
        public string SourceVolume { get; set; }
        public string TargetVolume { get; set; }
        public ScheduleMode Mode { get; set; }
        public DayOfWeek Day { get; set; }
        public DateTime Date { get; set; }
        public int MinuteOfDay { get; set; }
        public string Revision { get; set; }
        public DateTime? LastSyncUtc { get; set; }

        public BackupSettings()
        {
            Rules = new BackupRules();
            Day = DayOfWeek.Monday;
            Date = DateTime.Today.AddDays(1);
            MinuteOfDay = 20 * 60;
        }
    }

    public sealed class BackupReport
    {
        public DateTime StartedUtc { get; set; }
        public DateTime FinishedUtc { get; set; }
        public bool Scheduled { get; set; }
        public int Copied { get; set; }
        public int Updated { get; set; }
        public int Deleted { get; set; }
        public bool DeletionSkipped { get; set; }
        public int Existing { get; set; }
        public int Links { get; set; }
        public int Errors { get; set; }
        public List<string> Details { get; set; }
        internal bool FoldersBound { get; set; }

        public BackupReport()
        {
            Details = new List<string>();
        }

        internal void AddError(string path, Exception ex)
        {
            Errors++;
            if (Details.Count < 100) Details.Add(path + " — " + ex.Message);
        }
    }

    internal sealed class FolderTotals
    {
        public long Files { get; set; }
        public long Bytes { get; set; }
        public int Errors { get; set; }
        internal long Work { get; set; }
    }

    public sealed class BackupProgress
    {
        public bool Scanning { get; set; }
        public int Percent { get; set; }
        public long ProcessedFiles { get; set; }
        public long TotalFiles { get; set; }
        public string File { get; set; }
        public int WorkerId { get; set; }
        public DateTime WorkerStartedUtc { get; set; }
    }

    internal static class BackupEngine
    {
        private const FileAttributes Link = FileAttributes.ReparsePoint;
        private const FileAttributes DirectoryFlag = FileAttributes.Directory;
        private const string ExtendedPath = @"\\?\";

        public static void BindFolders(BackupSettings settings)
        {
            string source = NormalizeFolder(settings.Source, "источник");
            string targetRoot = NormalizeFolder(settings.TargetRoot ?? settings.Target, "папка копии");
            string target = settings.TargetRoot == null ? targetRoot : DestinationPath(source, targetRoot);
            string sourceVolume = VolumeOf(source);
            string targetVolume = VolumeOf(targetRoot);
            VerifyVolume(settings.SourceVolume, sourceVolume, "источник");
            VerifyVolume(settings.TargetVolume, targetVolume, "папка копии");

            if (PathsOverlap(source, sourceVolume, target, targetVolume))
                throw new IOException("Выберите отдельные папки. Одна папка не может находиться внутри другой.");

            CheckDirectory(target, targetRoot, false);
            settings.Source = source;
            settings.Target = target;
            if (settings.TargetRoot != null) settings.TargetRoot = targetRoot;
            settings.SourceVolume = sourceVolume;
            settings.TargetVolume = targetVolume;
        }

        public static bool PathsOverlap(string first, string firstVolume, string second, string secondVolume)
        {
            if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return false;
            if (!string.IsNullOrEmpty(firstVolume) && !string.IsNullOrEmpty(secondVolume))
            {
                if (!string.Equals(firstVolume, secondVolume, StringComparison.OrdinalIgnoreCase)) return false;
                first = first.Substring(2);
                second = second.Substring(2);
            }

            first = first.TrimEnd('\\') + "\\";
            second = second.TrimEnd('\\') + "\\";
            return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) ||
                second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
        }

        public static string DestinationPath(string source, string targetRoot)
        {
            string name = Path.GetFileName(source.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name))
                name = "Drive-" + char.ToUpperInvariant(source[0]);
            return Path.Combine(targetRoot, name);
        }

        public static FolderTotals Measure(string folder, string expectedVolume = null, string parent = null, string excludedFolder = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            var totals = new FolderTotals();
            if (string.IsNullOrWhiteSpace(folder)) return totals;
            var pending = new Stack<string>();
            try
            {
                string root = NormalizeFolder(parent ?? folder, "папка");
                VerifyVolume(expectedVolume, VolumeOf(root), "папка");
                if (parent != null && !AttributesIfPresent(folder).HasValue) return totals;
                pending.Push(folder);
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                totals.Errors++;
            }
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    string current = pending.Pop();
                    CheckDirectory(current, null);
                    foreach (string entry in Directory.EnumerateFileSystemEntries(WindowsPath(current)))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        try
                        {
                            FileAttributes attrs = File.GetAttributes(WindowsPath(entry));
                            if ((attrs & Link) != 0) continue;
                            if (current == folder && string.Equals(Path.GetFileName(entry), excludedFolder, StringComparison.OrdinalIgnoreCase)) continue;
                            if ((attrs & DirectoryFlag) != 0)
                                pending.Push(entry.StartsWith(ExtendedPath, StringComparison.Ordinal) ? entry.Substring(ExtendedPath.Length) : entry);
                            else
                            {
                                long size = new FileInfo(WindowsPath(entry)).Length;
                                totals.Files++;
                                totals.Bytes += size;
                                totals.Work += Math.Max(1L, size);
                            }
                        }
                        catch (Exception ex)
                        {
                            if (!IsFileError(ex)) throw;
                            totals.Errors++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!IsFileError(ex)) throw;
                    totals.Errors++;
                }
            }
            return totals;
        }

        public static BackupReport Run(BackupSettings settings, Action<BackupProgress> progress, AppState state = null)
        {
            BackupReport report = new BackupReport { StartedUtc = DateTime.UtcNow };
            FolderTotals totals = null;
            long completed = 0, processed = 0;
            try
            {
                BindFolders(settings);
                report.FoldersBound = true;
                if (settings.Rules == null) settings.Rules = new BackupRules();
                var policy = new BackupPolicyRun(settings, state, report);
                string targetRoot = settings.TargetRoot ?? settings.Target;
                if (progress != null)
                {
                    progress(new BackupProgress { Scanning = true });
                    totals = Measure(settings.Source, settings.SourceVolume);
                    PublishProgress(progress, totals, completed, processed, null, false);
                }
                var pending = new Stack<string>();
                pending.Push("");
                while (pending.Count != 0)
                {
                    string relative = pending.Pop();
                    string from = Path.Combine(settings.Source, relative);
                    string to = Path.Combine(settings.Target, relative);
                    try
                    {
                        CheckDirectory(from, null);
                        CheckDirectory(to, targetRoot);
                        foreach (string entry in Directory.EnumerateFileSystemEntries(WindowsPath(from)))
                        {
                            string relativeEntry = Path.Combine(relative, Path.GetFileName(entry));
                            try
                            {
                                FileAttributes attributes = File.GetAttributes(WindowsPath(entry));
                                if (policy.IsHistory(relativeEntry))
                                    throw new IOException("Это имя зарезервировано для истории версий задания.");
                                if ((attributes & Link) != 0)
                                    report.Links++;
                                else if ((attributes & DirectoryFlag) != 0)
                                    pending.Push(relativeEntry);
                                else
                                {
                                    long weight = progress == null ? 0 : Math.Max(1, new FileInfo(WindowsPath(entry)).Length);
                                    try
                                    {
                                        Action<long> transfer = progress == null ? (Action<long>)null :
                                            bytes => PublishProgress(progress, totals, completed + Math.Min(weight, bytes), processed, relativeEntry, false);
                                        policy.Copy(entry, Path.Combine(to, Path.GetFileName(entry)), relativeEntry, transfer);
                                    }
                                    finally
                                    {
                                        processed++;
                                        completed += weight;
                                        PublishProgress(progress, totals, completed, processed, relativeEntry, false);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                if (!IsFileError(ex)) throw;
                                report.AddError(relativeEntry, ex);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsFileError(ex)) throw;
                        report.AddError(relative.Length == 0 ? from : relative, ex);
                    }
                }
                policy.Finish();
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                report.AddError("Папки резервного копирования", ex);
            }

            report.FinishedUtc = DateTime.UtcNow;
            if (totals != null) PublishProgress(progress, totals, completed, processed, null, true);
            return report;
        }

        private static void PublishProgress(Action<BackupProgress> progress, FolderTotals totals, long work, long files, string path, bool finished)
        {
            if (progress == null) return;
            int percent = finished ? 100 : totals.Work == 0 ? 0 : (int)Math.Min(99, 100.0 * work / totals.Work);
            progress(new BackupProgress { Percent = percent, ProcessedFiles = files, TotalFiles = Math.Max(files, totals.Files), File = path });
        }

        internal static bool CopyNewFile(string source, string destination, Action<long> progress, Action<string> replace = null)
        {
            if (replace == null && HasExistingFile(destination)) return false;
            string temporary = Path.Combine(Path.GetDirectoryName(destination), ".local-backup-" + Guid.NewGuid().ToString("N") + ".tmp");
            temporary = WindowsPath(temporary);
            source = WindowsPath(source);
            destination = WindowsPath(destination);
            bool cleanUpTemporary = true;
            try
            {
                try
                {
                    using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (progress == null)
                            File.Copy(source, temporary, false);
                        else if (!CopyFileEx(source, temporary, (total, bytes, size, transferred, number, reason, from, to, data) =>
                            {
                                progress(bytes);
                                return 0;
                            }, IntPtr.Zero, IntPtr.Zero, 1))
                        {
                            int code = Marshal.GetLastWin32Error();
                            throw new IOException(new Win32Exception(code).Message, unchecked((int)0x80070000) | code);
                        }
                    }
                }
                catch (IOException ex)
                {
                    if (ex.HResult == unchecked((int)0x80070050) || ex.HResult == unchecked((int)0x800700B7))
                        cleanUpTemporary = false;
                    throw;
                }

                FileAttributes attributes = File.GetAttributes(temporary);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(temporary, attributes & ~FileAttributes.ReadOnly);
                using (var output = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None))
                    output.Flush(true);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(temporary, attributes);

                if (replace != null)
                {
                    replace(temporary);
                    cleanUpTemporary = false;
                    return true;
                }

                try
                {
                    File.Move(temporary, destination);
                    cleanUpTemporary = false;
                    return true;
                }
                catch (IOException)
                {
                    if (HasExistingFile(destination)) return false;
                    throw;
                }
            }
            finally
            {
                FileAttributes? leftover = cleanUpTemporary ? AttributesIfPresent(temporary) : null;
                if (leftover.HasValue)
                {
                    if ((leftover.Value & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(temporary, leftover.Value & ~FileAttributes.ReadOnly);
                    File.Delete(temporary);
                }
            }
        }

        internal static void ReplaceFile(string staged, string destination)
        {
            const uint replaceExistingAndWriteThrough = 0x1 | 0x8;
            if (!MoveFileEx(WindowsPath(staged), WindowsPath(destination), replaceExistingAndWriteThrough))
            {
                var error = new Win32Exception();
                throw new IOException("Не удалось заменить копию: " + error.Message, error);
            }
        }

        internal static bool HasExistingFile(string path)
        {
            FileAttributes? attributes = AttributesIfPresent(path);
            if (!attributes.HasValue) return false;
            if ((attributes.Value & (DirectoryFlag | Link)) != 0)
                throw new IOException("На месте файла уже существует папка или ссылка: " + path);
            return true;
        }

        private static string NormalizeFolder(string path, string role)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new IOException("Укажите папку: " + role + ".");
            path = path.Trim();
            if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                throw new IOException("Выберите папку на локальном диске: " + role + ".");
            string full = Path.GetFullPath(path);
            CheckDirectory(full, null);

            var expanded = new StringBuilder(32768);
            uint length = GetLongPathName(ExtendedPath + full, expanded, (uint)expanded.Capacity);
            if (length == 0 || length >= expanded.Capacity)
                throw new IOException("Не удалось определить путь: " + full, new Win32Exception());
            full = expanded.ToString().Substring(ExtendedPath.Length);
            return full.Length == 3 ? full : full.TrimEnd('\\');
        }

        internal static void CheckDirectory(string path, string existingRoot, bool create = true)
        {
            var missing = new Stack<string>();
            bool allowCreate = existingRoot != null;
            for (DirectoryInfo current = new DirectoryInfo(path); current != null; current = current.Parent)
            {
                if (string.Equals(current.FullName, existingRoot, StringComparison.OrdinalIgnoreCase))
                    allowCreate = false;
                FileAttributes? attributes = AttributesIfPresent(current.FullName);
                if (!attributes.HasValue && allowCreate)
                {
                    missing.Push(current.FullName);
                    continue;
                }
                if (!attributes.HasValue)
                    throw new DirectoryNotFoundException("Папка недоступна: " + current.FullName);
                if ((attributes.Value & (DirectoryFlag | Link)) != DirectoryFlag)
                    throw new IOException("Ожидалась обычная папка: " + current.FullName);
            }

            if (create)
                while (missing.Count > 0) Directory.CreateDirectory(WindowsPath(missing.Pop()));
        }

        internal static FileAttributes? AttributesIfPresent(string path)
        {
            try { return File.GetAttributes(WindowsPath(path)); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static string WindowsPath(string path)
        {
            return path.Length >= 248 && !path.StartsWith(ExtendedPath, StringComparison.Ordinal)
                ? ExtendedPath + path : path;
        }

        private static string VolumeOf(string path)
        {
            var volume = new StringBuilder(64);
            if (!GetVolumeNameForVolumeMountPoint(Path.GetPathRoot(path), volume, (uint)volume.Capacity))
                throw new IOException("Не удалось определить локальный диск: " + path, new Win32Exception());
            return volume.ToString();
        }

        private static void VerifyVolume(string expected, string actual, string role)
        {
            if (!string.IsNullOrEmpty(expected) && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Буква диска теперь принадлежит другому тому: " + role + ".");
        }

        internal static bool IsFileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathName(string path, StringBuilder output, uint capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder volume, uint capacity);

        private delegate uint CopyProgressRoutine(long total, long bytes, long streamSize, long streamBytes,
            uint stream, uint reason, IntPtr source, IntPtr target, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CopyFileEx(string source, string target, CopyProgressRoutine progress, IntPtr data, IntPtr cancel, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string source, string target, uint flags);
    }
}
