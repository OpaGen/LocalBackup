using System;
using System.Collections.Generic;
using System.IO;

namespace LocalBackup
{
    internal sealed class ProfileStore
    {
        private readonly AppState legacy;
        private readonly string profilesDirectory;

        public ProfileStore(string directory)
        {
            legacy = new AppState(directory);
            profilesDirectory = Path.Combine(directory, "jobs");
        }

        public AppState NewProfile() { return Open(Guid.NewGuid().ToString("N")); }

        public AppState Open(string id)
        {
            if (id == null) return legacy;
            Guid value;
            if (!Guid.TryParseExact(id, "N", out value)) return null;
            string key = value.ToString("N");
            return new AppState(Path.Combine(profilesDirectory, key), key);
        }

        public List<AppState> List()
        {
            var results = new List<AppState>();
            if (legacy.HasSettings) results.Add(legacy);
            if (Directory.Exists(profilesDirectory))
            {
                string[] folders = Directory.GetDirectories(profilesDirectory);
                Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
                foreach (string folder in folders)
                {
                    AppState profile = Open(Path.GetFileName(folder));
                    if (profile != null && profile.HasSettings) results.Add(profile);
                }
            }
            return results;
        }

        public void Save(AppState profile, BackupSettings settings, string executable)
        {
            if (string.IsNullOrWhiteSpace(settings.Name)) throw new IOException("Введите название задания.");
            settings.Name = settings.Name.Trim();
            using (FileStream held = legacy.TryLock("jobs.lock"))
            {
                if (held == null) throw new IOException("Другое задание сохраняется. Повторите попытку.");
                BackupJob.SaveConfiguration(profile, settings, executable, draft =>
                {
                    foreach (AppState other in List())
                    {
                        if (other.ProfileId == profile.ProfileId) continue;
                        BackupSettings existing;
                        try { existing = other.LoadSettings(); }
                        catch (InvalidOperationException) { continue; }
                        bool overlap = BackupEngine.PathsOverlap(draft.Target, draft.TargetVolume, existing.Target, existing.TargetVolume) ||
                            BackupEngine.PathsOverlap(draft.Target, draft.TargetVolume, existing.Source, existing.SourceVolume) ||
                            BackupEngine.PathsOverlap(draft.Source, draft.SourceVolume, existing.Target, existing.TargetVolume);
                        if (overlap)
                            throw new IOException("Папки пересекаются с заданием «" + DisplayName(existing) +
                                "». Укажите пути так, чтобы папка копии была отдельно от источников и копий других заданий.");
                    }
                });
            }
        }

        public int RunScheduled(string[] args)
        {
            if (args.Length < 2 || args.Length > 3 || args[0] != "--scheduled") return 3;
            AppState profile = Open(args.Length == 3 ? args[1] : null);
            if (profile == null) return 3;
            return Directory.Exists(profile.DirectoryPath) ? BackupJob.RunScheduled(profile, args[args.Length - 1]) : 0;
        }

        public static string DisplayName(BackupSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.Name)) return settings.Name;
            if (string.IsNullOrWhiteSpace(settings.Source)) return "Новое задание";
            string name = Path.GetFileName(settings.Source.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? settings.Source : name;
        }
    }
}
