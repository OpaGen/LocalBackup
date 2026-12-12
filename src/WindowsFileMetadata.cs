using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace LocalBackup
{
    internal static class WindowsFileMetadata
    {
        private const int NoMoreStreams = 38;
        private const int StreamsUnsupported = 87;
        private const uint GenericRead = 0x80000000;
        private const uint OpenExisting = 3;

        public static string Digest(string path)
        {
            path = BackupEngine.WindowsPath(path);
            List<string> names = NamedStreams(path);
            names.Sort(StringComparer.Ordinal);
            using (var summary = new MemoryStream())
            using (var writer = new BinaryWriter(summary))
            using (var sha = SHA256.Create())
            {
                using (var primary = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    writer.Write(sha.ComputeHash(primary));
                foreach (string name in names)
                {
                    writer.Write(name);
                    using (SafeFileHandle handle = CreateFile(BackupEngine.WindowsPath(path + name), GenericRead,
                        (uint)(FileShare.Read | FileShare.Delete), IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
                    {
                        if (handle.IsInvalid) throw FileError("Не удалось прочитать поток файла.");
                        using (var stream = new FileStream(handle, FileAccess.Read)) writer.Write(sha.ComputeHash(stream));
                    }
                }
                writer.Flush();
                summary.Position = 0;
                return Convert.ToBase64String(sha.ComputeHash(summary));
            }
        }

        public static void WithWritableFile(string path, Action action)
        {
            path = BackupEngine.WindowsPath(path);
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Ожидался обычный файл: " + path);
            bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            if (readOnly)
            {
                using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    FileInformation info;
                    if (!GetFileInformationByHandle(file.SafeFileHandle, out info))
                        throw FileError("Не удалось проверить жёсткие ссылки файла.");
                    if (info.Links > 1)
                        throw new IOException("Файл только для чтения имеет жёсткие ссылки: " + path);
                }
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
            try { action(); }
            catch
            {
                if (readOnly && File.Exists(path)) File.SetAttributes(path, attributes);
                throw;
            }
        }

        private static List<string> NamedStreams(string path)
        {
            var names = new List<string>();
            StreamInformation stream;
            IntPtr search = FindFirstStreamW(path, 0, out stream, 0);
            if (search == new IntPtr(-1))
            {
                int code = Marshal.GetLastWin32Error();
                if (code != NoMoreStreams && code != StreamsUnsupported)
                    throw FileError("Не удалось определить потоки файла.", code);
                return names;
            }
            try
            {
                do
                {
                    if (stream.Name != "::$DATA") names.Add(stream.Name);
                } while (FindNextStreamW(search, out stream));
                int error = Marshal.GetLastWin32Error();
                if (error != NoMoreStreams) throw FileError("Не удалось определить потоки файла.", error);
            }
            finally { FindClose(search); }
            return names;
        }

        private static IOException FileError(string message, int? code = null)
        {
            return new IOException(message, new Win32Exception(code ?? Marshal.GetLastWin32Error()));
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StreamInformation
        {
            public long Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public uint Attributes;
            public FILETIME Creation;
            public FILETIME Access;
            public FILETIME Modified;
            public uint Volume;
            public uint SizeHigh;
            public uint SizeLow;
            public uint Links;
            public uint IndexHigh;
            public uint IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr FindFirstStreamW(string path, int infoLevel, out StreamInformation data, uint flags);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindNextStreamW(IntPtr search, out StreamInformation data);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr search);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    }
}
