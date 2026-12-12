using System;
using System.Collections.Generic;
using System.IO;

namespace LocalBackup
{
    public sealed class BackupRules
    {
        public bool DeleteRemoved { get; set; }
        public bool UpdateChanged { get; set; }
        public bool KeepVersions { get; set; }
        public bool VerifyContents { get; set; }
        public int VersionLimit { get; set; }

        public BackupRules() { VersionLimit = 5; }

        internal void Validate()
        {
            if (KeepVersions && (VersionLimit < 1 || VersionLimit > 100))
                throw new IOException("Укажите от 1 до 100 предыдущих версий на файл.");
        }

        internal bool SameAs(BackupRules other)
        {
            return DeleteRemoved == other.DeleteRemoved && UpdateChanged == other.UpdateChanged &&
                KeepVersions == other.KeepVersions && VerifyContents == other.VerifyContents && VersionLimit == other.VersionLimit;
        }
    }

    public sealed class TrackedFile
    {
        public string RelativePath { get; set; }
        public long Bytes { get; set; }
        public long ModifiedUtc { get; set; }
        public string Digest { get; set; }

        internal static TrackedFile Read(string path, string relative, bool verify)
        {
            string windowsPath = BackupEngine.WindowsPath(path);
            var file = new FileInfo(windowsPath);
            var result = new TrackedFile { RelativePath = relative, Bytes = file.Length, ModifiedUtc = file.LastWriteTimeUtc.Ticks };
            if (verify) result.Digest = WindowsFileMetadata.Digest(windowsPath);
            return result;
        }

        internal bool Matches(TrackedFile other)
        {
            return Bytes == other.Bytes && (Digest != null && other.Digest != null
                ? Digest == other.Digest
                : ModifiedUtc == other.ModifiedUtc);
        }
    }

    public sealed class BackupInventory
    {
        public string Source { get; set; }
        public string Target { get; set; }
        public string SourceVolume { get; set; }
        public string TargetVolume { get; set; }
        public List<TrackedFile> Files { get; set; }

        public BackupInventory() { Files = new List<TrackedFile>(); }

        internal BackupInventory(BackupSettings settings) : this()
        {
            Source = settings.Source;
            Target = settings.Target;
            SourceVolume = settings.SourceVolume;
            TargetVolume = settings.TargetVolume;
        }

        internal bool IsFor(BackupSettings settings)
        {
            return string.Equals(Source, settings.Source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Target, settings.Target, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(SourceVolume, settings.SourceVolume, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(TargetVolume, settings.TargetVolume, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class BackupPolicyRun
    {
        private readonly BackupSettings settings;
        private readonly BackupRules rules;
        private readonly AppState state;
        private readonly BackupReport report;
        private readonly BackupHistory history;
        private readonly Dictionary<string, TrackedFile> tracked;
        private readonly HashSet<string> seen;

        public BackupPolicyRun(BackupSettings settings, AppState state, BackupReport report)
        {
            this.settings = settings;
            this.state = state;
            this.report = report;
            rules = settings.Rules;
            rules.Validate();
            history = new BackupHistory(settings.Target, state == null ? null : state.ProfileId);
            if (!rules.DeleteRemoved) return;
            if (state == null) throw new IOException("Для удаления файлов необходимо сохранённое задание.");
            tracked = new Dictionary<string, TrackedFile>(StringComparer.Ordinal);
            seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                BackupInventory inventory = state.LoadInventory();
                if (inventory != null && inventory.IsFor(settings))
                {
                    if (inventory.Files == null) throw new IOException("В списке отсутствуют записи о файлах.");
                    foreach (TrackedFile file in inventory.Files)
                    {
                        if (file == null || string.IsNullOrEmpty(file.RelativePath) || file.Digest == null ||
                            file.Digest.Length != 44 || file.Bytes < 0 || tracked.ContainsKey(file.RelativePath))
                            throw new IOException("Некорректная запись в списке файлов.");
                        SafePath(settings.Source, file.RelativePath);
                        tracked.Add(file.RelativePath, file);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is InvalidOperationException) && !BackupEngine.IsFileError(ex)) throw;
                tracked.Clear();
                report.AddError("Список файлов для удаления", ex);
            }
        }

        public bool IsHistory(string relative)
        {
            return string.Equals(relative, history.FolderName, StringComparison.OrdinalIgnoreCase) &&
                (rules.KeepVersions || history.Exists);
        }

        public void Copy(string source, string destination, string relative, Action<long> progress)
        {
            if (seen != null) seen.Add(relative);
            if (BackupEngine.CopyNewFile(source, destination, progress))
            {
                report.Copied++;
                if (tracked != null) Track(destination, relative);
                return;
            }

            if (!rules.UpdateChanged && !rules.KeepVersions && tracked == null)
            {
                report.Existing++;
                return;
            }

            TrackedFile original = TrackedFile.Read(destination, relative, rules.VerifyContents);
            TrackedFile input = TrackedFile.Read(source, relative, rules.VerifyContents);
            if (original.Matches(input))
            {
                if (tracked != null) TrackMatchingCopy(source, destination, relative, original);
                report.Existing++;
            }
            else if (rules.UpdateChanged || rules.KeepVersions)
            {
                BackupEngine.CopyNewFile(source, destination, progress, staged =>
                {
                    string archived = null;
                    try
                    {
                        BackupEngine.HasExistingFile(destination);
                        if (!original.Matches(TrackedFile.Read(destination, relative, rules.VerifyContents)))
                            throw new IOException("Копия изменилась во время синхронизации: " + relative);
                        if (rules.KeepVersions) archived = history.Archive(destination, relative, false);
                        WindowsFileMetadata.WithWritableFile(destination, () => BackupEngine.ReplaceFile(staged, destination));
                    }
                    catch
                    {
                        if (archived != null) BackupHistory.RemoveVersion(archived);
                        throw;
                    }
                });
                report.Updated++;
                if (tracked != null) Track(destination, relative);
            }
            else
                report.Existing++;
        }

        public void Finish()
        {
            if (tracked != null)
            {
                if (report.Errors == 0) RemoveMissing();
                else report.DeletionSkipped = true;
                var inventory = new BackupInventory(settings);
                inventory.Files.AddRange(tracked.Values);
                state.SaveInventory(inventory);
            }
            if (rules.KeepVersions) history.Prune(rules.VersionLimit, report);
        }

        private void Track(string destination, string relative)
        {
            tracked[relative] = TrackedFile.Read(destination, relative, true);
        }

        private void TrackMatchingCopy(string source, string destination, string relative, TrackedFile original)
        {
            if (original.Digest != null)
            {
                tracked[relative] = original;
                return;
            }
            TrackedFile previous;
            if (tracked.TryGetValue(relative, out previous) && previous.Matches(original)) return;
            TrackedFile verified = TrackedFile.Read(destination, relative, true);
            if (verified.Matches(TrackedFile.Read(source, relative, true))) tracked[relative] = verified;
        }

        private void RemoveMissing()
        {
            // Revalidate both volumes after the traversal and before touching any existing copy.
            BackupEngine.BindFolders(settings);
            var entries = new List<TrackedFile>(tracked.Values);
            foreach (TrackedFile record in entries)
            {
                string relative = record.RelativePath;
                if (seen.Contains(relative)) continue;
                try
                {
                    string source = SafePath(settings.Source, relative);
                    string target = SafePath(settings.Target, relative);
                    BackupEngine.CheckDirectory(Path.GetDirectoryName(source), settings.Source, false);
                    if (BackupEngine.AttributesIfPresent(source).HasValue) continue;
                    BackupEngine.CheckDirectory(Path.GetDirectoryName(target), settings.Target, false);
                    if (BackupEngine.HasExistingFile(target))
                    {
                        using (File.Open(BackupEngine.WindowsPath(target), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                        {
                            if (!record.Matches(TrackedFile.Read(target, relative, true)))
                                throw new IOException("Файл в копии изменён после последней синхронизации.");
                            if (BackupEngine.AttributesIfPresent(source).HasValue) continue;
                            if (rules.KeepVersions) history.Archive(target, relative, true);
                            else WindowsFileMetadata.WithWritableFile(target, () => File.Delete(BackupEngine.WindowsPath(target)));
                            report.Deleted++;
                        }
                    }
                    tracked.Remove(relative);
                }
                catch (Exception ex)
                {
                    if (!BackupEngine.IsFileError(ex)) throw;
                    report.AddError(relative, ex);
                }
            }
        }

        private static string SafePath(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
                throw new IOException("Некорректный путь в списке файлов.");
            string prefix = root.TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (full.Length <= prefix.Length || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(full.Substring(prefix.Length), relative, StringComparison.Ordinal))
                throw new IOException("Некорректный путь в списке файлов.");
            return full;
        }
    }
}
