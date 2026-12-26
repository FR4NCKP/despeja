// Medir y borrar. Todo lo que toca el disco vive aquí.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace Despeja
{
    /// Una carpeta (se borra su contenido, no la carpeta) o un archivo.
    public class Target
    {
        public string Path;
        public int MinAgeHours; // 0 = cualquier antigüedad

        public Target(string path, int minAgeHours = 0)
        {
            Path = path;
            MinAgeHours = minAgeHours;
        }
    }

    public class DeleteResult
    {
        public long Freed;
        public int Skipped; // archivos en uso o sin permiso
    }

    public static class Cleaner
    {
        // El prefijo permite rutas de más de 260 caracteres (Gradle, npm).
        static string Long(string path)
        {
            return path.StartsWith(@"\\") ? path : @"\\?\" + path;
        }

        static bool IsLink(FileSystemInfo f)
        {
            return (f.Attributes & FileAttributes.ReparsePoint) != 0;
        }

        static bool OldEnough(FileSystemInfo f, int minAgeHours)
        {
            if (minAgeHours == 0) return true;
            // Un archivo recién extraído conserva su fecha de modificación antigua: cuentan las dos.
            DateTime newest = f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc;
            return newest < DateTime.UtcNow.AddHours(-minAgeHours);
        }

        /// Rutas demasiado amplias para borrarlas, aunque un error las pusiera en la lista.
        static bool IsSafeRoot(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;
            string p = Path.GetFullPath(path).TrimEnd('\\');
            if (p.Split('\\').Length < 3) return false;
            string[] forbidden =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.System)
            };
            foreach (string f in forbidden)
                if (f.Length > 0 && (f + "\\").StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        static FileSystemInfo[] Children(DirectoryInfo dir)
        {
            try { return dir.GetFileSystemInfos(); }
            catch (IOException) { return new FileSystemInfo[0]; }
            catch (UnauthorizedAccessException) { return new FileSystemInfo[0]; }
        }

        public static long Measure(IEnumerable<Target> targets)
        {
            long total = 0;
            foreach (Target t in targets)
            {
                if (!IsSafeRoot(t.Path)) continue;
                var file = new FileInfo(Long(t.Path));
                if (file.Exists) { if (!IsLink(file) && OldEnough(file, t.MinAgeHours)) total += file.Length; continue; }
                var dir = new DirectoryInfo(Long(t.Path));
                if (dir.Exists && !IsLink(dir)) total += MeasureDir(dir, t.MinAgeHours);
            }
            return total;
        }

        static long MeasureDir(DirectoryInfo dir, int age)
        {
            long total = 0;
            foreach (FileSystemInfo child in Children(dir))
            {
                if (IsLink(child)) continue;
                var sub = child as DirectoryInfo;
                if (sub != null) total += MeasureDir(sub, age);
                else if (OldEnough(child, age)) total += ((FileInfo)child).Length;
            }
            return total;
        }

        public static DeleteResult Delete(IEnumerable<Target> targets)
        {
            var result = new DeleteResult();
            foreach (Target t in targets)
            {
                if (!IsSafeRoot(t.Path)) continue;
                var file = new FileInfo(Long(t.Path));
                if (file.Exists) { if (!IsLink(file) && OldEnough(file, t.MinAgeHours)) DeleteFile(file, result); continue; }
                var dir = new DirectoryInfo(Long(t.Path));
                if (dir.Exists && !IsLink(dir)) DeleteContents(dir, t.MinAgeHours, result);
            }
            return result;
        }

        static void DeleteContents(DirectoryInfo dir, int age, DeleteResult result)
        {
            foreach (FileSystemInfo child in Children(dir))
            {
                // Un enlace puede apuntar a archivos personales: ni se sigue ni se toca.
                if (IsLink(child)) continue;
                var sub = child as DirectoryInfo;
                if (sub == null)
                {
                    if (OldEnough(child, age)) DeleteFile((FileInfo)child, result);
                    continue;
                }
                bool old = OldEnough(sub, age); // antes de vaciarla: vaciarla cambia su fecha
                DeleteContents(sub, age, result);
                if (!old) continue;
                try { sub.Delete(false); } // false: solo si quedó vacía
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static void DeleteFile(FileInfo file, DeleteResult result)
        {
            try
            {
                long size = file.Length;
                if (file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
                result.Freed += size;
            }
            catch (IOException) { result.Skipped++; }
            catch (UnauthorizedAccessException) { result.Skipped++; }
        }

        /// Windows Update no debe estar escribiendo mientras se borran sus descargas.
        public static void DeleteWindowsUpdate(IEnumerable<Target> targets)
        {
            var stopped = new List<ServiceController>();
            try
            {
                foreach (string name in new[] { "wuauserv", "bits" })
                {
                    var service = new ServiceController(name);
                    if (service.Status != ServiceControllerStatus.Running) continue;
                    stopped.Add(service);
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(40));
                }
                Delete(targets);
            }
            finally
            {
                foreach (ServiceController service in stopped)
                    try { service.Start(); } catch (InvalidOperationException) { }
            }
        }

        // ---------- Papelera ----------

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, int flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        public static long RecycleBinSize(string drive)
        {
            var info = new SHQUERYRBINFO();
            info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
            return SHQueryRecycleBin(drive, ref info) == 0 ? info.i64Size : 0;
        }

        public static void EmptyRecycleBin(string drive)
        {
            SHEmptyRecycleBin(IntPtr.Zero, drive, 7); // sin confirmación, progreso ni sonido
        }

        public static bool SendToRecycleBin(string path, IntPtr owner)
        {
            var op = new SHFILEOPSTRUCT();
            op.hwnd = owner;
            op.wFunc = 3; // FO_DELETE
            op.pFrom = path + "\0\0";
            // ALLOWUNDO | NOCONFIRMATION | SILENT | WANTNUKEWARNING:
            // si no cabe en la Papelera, Windows avisa antes de borrar para siempre.
            op.fFlags = 0x40 | 0x10 | 0x4 | 0x4000;
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
        }
    }
}
