using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LocalBackup
{
    internal sealed class BackupHistory
    {
        private const string Signature = "Local Backup history v1";
        private const string Timestamp = "yyyyMMdd'T'HHmmssfffffff'Z'";
        private const string Marker = "history.txt";
        private const string OriginalPath = "Путь.txt";
        private readonly string target;
        private readonly string root;

        public BackupHistory(string target, string profileId)
        {
            this.target = target;
            root = Location(target, profileId);
            FolderName = Path.GetFileName(root);
        }

        public static string Location(string target, string profileId)
        {
            return Path.Combine(target, ".LocalBackup-History-" + (profileId ?? "legacy"));
        }

        public string FolderName { get; private set; }
        public bool Exists { get { return BackupEngine.AttributesIfPresent(root).HasValue; } }

        public string Archive(string file, string relative, bool move)
        {
            EnsureRoot();
            string bucket = Path.Combine(root, DirectoryName(relative));
            EnsureMarker(bucket, Path.Combine(bucket, OriginalPath), relative, root);
            string id = DateTime.UtcNow.ToString(Timestamp, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
            string version = Path.Combine(bucket, id);
            BackupEngine.CheckDirectory(version, bucket);
            string stored = Path.Combine(version, Path.GetFileName(relative));
            try
            {
                if (move)
                    File.Move(BackupEngine.WindowsPath(file), BackupEngine.WindowsPath(stored));
                else if (!BackupEngine.CopyNewFile(file, stored, null))
                    throw new IOException("Такая версия файла уже существует.");
                return stored;
            }
            catch
            {
                if (Directory.GetFileSystemEntries(BackupEngine.WindowsPath(version)).Length == 0)
                    Directory.Delete(BackupEngine.WindowsPath(version));
                throw;
            }
        }

        public void Prune(int limit, BackupReport report)
        {
            if (!Exists) return;
            BackupEngine.CheckDirectory(root, null);
            if (!MarkerMatches(Path.Combine(root, Marker), Signature))
                throw new IOException("Не удалось подтвердить, что папка принадлежит истории версий задания: " + root);
            foreach (string bucket in Directory.EnumerateDirectories(BackupEngine.WindowsPath(root)))
            {
                try
                {
                    if (!IsPlainDirectory(bucket)) continue;
                    string pathFile = Path.Combine(bucket, OriginalPath);
                    if (!BackupEngine.HasExistingFile(pathFile)) continue;
                    string relative = File.ReadAllText(BackupEngine.WindowsPath(pathFile));
                    if (Path.GetFileName(bucket) != DirectoryName(relative)) continue;
                    string original = Path.GetFileName(relative);
                    var versions = new List<string>();
                    foreach (string version in Directory.EnumerateDirectories(BackupEngine.WindowsPath(bucket)))
                    {
                        if (IsPlainDirectory(version) && IsVersionName(Path.GetFileName(version)) &&
                            BackupEngine.HasExistingFile(Path.Combine(version, original))) versions.Add(version);
                    }
                    versions.Sort(StringComparer.Ordinal);
                    for (int i = 0; i < versions.Count - limit; i++)
                    {
                        RemoveVersion(Path.Combine(versions[i], original));
                    }
                }
                catch (Exception ex)
                {
                    if (!BackupEngine.IsFileError(ex)) throw;
                    report.AddError("Очистка истории: " + Path.GetFileName(bucket), ex);
                }
            }
        }

        public static void RemoveVersion(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!IsPlainDirectory(directory) || !BackupEngine.HasExistingFile(path)) return;
            string file = BackupEngine.WindowsPath(path);
            WindowsFileMetadata.WithWritableFile(file, () => File.Delete(file));
            if (Directory.GetFileSystemEntries(BackupEngine.WindowsPath(directory)).Length == 0)
                Directory.Delete(BackupEngine.WindowsPath(directory));
        }

        private void EnsureRoot()
        {
            EnsureMarker(root, Path.Combine(root, Marker), Signature, target);
        }

        private static void EnsureMarker(string directory, string path, string value, string parent)
        {
            BackupEngine.CheckDirectory(directory, parent);
            if (MarkerMatches(path, value)) return;
            if (Directory.GetFileSystemEntries(BackupEngine.WindowsPath(directory)).Length != 0)
                throw new IOException("Папка истории занята другими файлами: " + directory);
            using (var stream = new FileStream(BackupEngine.WindowsPath(path), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream)) writer.Write(value);
        }

        private static bool MarkerMatches(string path, string value)
        {
            return BackupEngine.HasExistingFile(path) && File.ReadAllText(BackupEngine.WindowsPath(path)) == value;
        }

        private static bool IsPlainDirectory(string path)
        {
            FileAttributes? flag = BackupEngine.AttributesIfPresent(path);
            return flag.HasValue && (flag.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }

        private static bool IsVersionName(string name)
        {
            int split = name.IndexOf('-');
            DateTime timestamp;
            Guid id;
            return split > 0 && DateTime.TryParseExact(name.Substring(0, split), Timestamp, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out timestamp) && Guid.TryParseExact(name.Substring(split + 1), "N", out id);
        }

        private static string DirectoryName(string relative)
        {
            string leaf = Path.GetFileName(relative);
            if (string.IsNullOrEmpty(leaf)) throw new IOException("Пустое имя файла в истории.");
            using (var hash = SHA256.Create())
            {
                string digest = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(relative))).Replace("-", "");
                return leaf.Substring(0, Math.Min(leaf.Length, 36)) + "-" + digest;
            }
        }
    }
}
