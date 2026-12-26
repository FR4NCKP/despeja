// Medir y borrar. Todo lo que toca el disco vive aquí.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
            public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFile(string name, out WIN32_FIND_DATA data);
        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr handle);

        /// ¿Lleva a otro lugar? Las carpetas de OneDrive también son "puntos de análisis", pero no son enlaces.
        public static bool IsLink(FileSystemInfo f)
        {
            if ((f.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            WIN32_FIND_DATA data;
            IntPtr handle = FindFirstFile(Long(f.FullName).TrimEnd('\\'), out data);
            if (handle == new IntPtr(-1)) return true; // ante la duda, no se sigue
            FindClose(handle);
            return (data.dwReserved0 & 0x20000000) != 0; // IsReparseTagNameSurrogate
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
                Catalog.Profile, Catalog.Local, Catalog.Roaming,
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

        public static FileSystemInfo[] Children(DirectoryInfo dir)
        {
            try { return dir.GetFileSystemInfos(); }
            catch (IOException) { return new FileSystemInfo[0]; }
            catch (UnauthorizedAccessException) { return new FileSystemInfo[0]; }
        }

        /// Lo que ocupa aquí: los archivos de OneDrive que solo están en la nube no ocupan disco.
        public static long OnDisk(FileInfo f)
        {
            const int cloud = 0x441000; // OFFLINE | RECALL_ON_OPEN | RECALL_ON_DATA_ACCESS
            return ((int)f.Attributes & cloud) != 0 ? 0 : f.Length;
        }

        /// Tamaño de una carpeta y la fecha de lo último que cambió dentro.
        public static long Survey(string path, out DateTime newest)
        {
            var root = new DirectoryInfo(Long(path));
            newest = root.CreationTimeUtc;
            long total = 0;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(root);
            while (pending.Count > 0)
                foreach (FileSystemInfo child in Children(pending.Pop()))
                {
                    if (IsLink(child)) continue;
                    var dir = child as DirectoryInfo;
                    if (dir != null) { pending.Push(dir); continue; }
                    total += OnDisk((FileInfo)child);
                    if (child.LastWriteTimeUtc > newest) newest = child.LastWriteTimeUtc;
                    if (child.CreationTimeUtc > newest) newest = child.CreationTimeUtc;
                }
            return total;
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

        /// En su propio hilo: mover una carpeta con muchos archivos puede tardar.
        public static Task<bool> Recycle(string path, IntPtr owner)
        {
            var done = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate()
            {
                try { done.SetResult(SendToRecycleBin(path, owner)); }
                catch (Exception ex) { done.SetException(ex); }
            });
            thread.SetApartmentState(ApartmentState.STA); // lo exige el Explorador
            thread.IsBackground = true;
            thread.Start();
            return done.Task;
        }

        public static bool SendToRecycleBin(string path, IntPtr owner)
        {
            if (Guard.WhyNot(path) != null) return false;
            var op = new SHFILEOPSTRUCT();
            op.hwnd = owner;
            op.wFunc = 3; // FO_DELETE
            op.pFrom = path + "\0\0";
            // ALLOWUNDO | NOCONFIRMATION | SILENT | WANTNUKEWARNING:
            // si no cabe en la Papelera, Windows avisa antes de borrar para siempre.
            op.fFlags = 0x40 | 0x10 | 0x4 | 0x4000;
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path);
        }
    }
}
