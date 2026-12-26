// Qué se considera basura. Para añadir algo nuevo, se agrega aquí.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Despeja
{
    public enum Kind { Paths, RecycleBin, Recycle, OpenOnly, ViewOnly }

    public class Entry
    {
        public string Id;
        public string Name;
        public string Detail;
        public Kind Kind = Kind.Paths;
        public List<Target> Targets = new List<Target>();
        public long MinSize = 1L << 20;      // por debajo no vale la pena mostrarlo
        public string Process;               // si está abierto, hay que cerrarlo antes
        public string ProcessName;
        public bool Admin;
        public bool AskFirst;                // contiene cosas del usuario: pide confirmación
        public string Warning = "";          // lo que conviene saber al confirmar
        public string OpenUri;               // para OpenOnly
        public string OpenLabel;
        public long KnownSize = -1;          // tamaño ya conocido, no hay que medir
    }

    public static class Catalog
    {
        const long MB = 1L << 20;

        static string Env(string name) { return Environment.GetEnvironmentVariable(name) ?? ""; }
        public static readonly string Local = Env("LOCALAPPDATA");
        public static readonly string Roaming = Env("APPDATA");
        public static readonly string Profile = Env("USERPROFILE");
        public static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        public static readonly string SystemDrive = Path.GetPathRoot(Windows);

        public static bool IsOn(string drive, string path)
        {
            return path.StartsWith(drive, StringComparison.OrdinalIgnoreCase);
        }

        /// Deja solo lo que está en el disco elegido.
        static List<Entry> OnDrive(string drive, IEnumerable<Entry> entries)
        {
            var list = new List<Entry>();
            foreach (Entry e in entries)
            {
                if (e.Kind == Kind.RecycleBin) { list.Add(e); continue; } // cada disco tiene la suya
                e.Targets.RemoveAll(t => !IsOn(drive, t.Path));
                if (e.Targets.Count > 0) list.Add(e);
            }
            return list;
        }

        /// Discos internos o externos conectados. Sin memorias USB, CD ni unidades de red.
        public static List<DriveInfo> Drives()
        {
            return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        }

        static string L(string p) { return Path.Combine(Local, p); }
        static string R(string p) { return Path.Combine(Roaming, p); }
        static string U(string p) { return Path.Combine(Profile, p); }

        static Entry Make(string id, string name, string detail, params string[] paths)
        {
            var e = new Entry { Id = id, Name = name, Detail = detail };
            foreach (string p in paths) e.Targets.Add(new Target(p));
            return e;
        }

        static string[] Dirs(string parent, string pattern = "*")
        {
            try { return Directory.Exists(parent) ? Directory.GetDirectories(parent, pattern) : new string[0]; }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        // ---------- Basura segura ----------

        /// Los únicos que se borran con permiso de administrador: rutas fijas de Windows.
        public static List<Entry> AdminEntries()
        {
            string wer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER");
            var list = new List<Entry>();

            Entry update = Make("wu", "Descargas de Windows Update", "Actualizaciones que Windows ya descargó. Si falta alguna, la baja otra vez.",
                Path.Combine(Windows, @"SoftwareDistribution\Download"));
            if (!UpdatePending()) list.Add(update);

            Entry temp = Make("wintemp", "Temporales de Windows", "Restos de instaladores e informes de errores del sistema.",
                Path.Combine(wer, "ReportArchive"), Path.Combine(wer, "ReportQueue"));
            temp.Targets.Add(new Target(Path.Combine(Windows, "Temp"), 48));
            list.Add(temp);

            list.Add(Make("dumps", "Registros de pantallas azules", "Solo sirven para que un técnico investigue un fallo pasado.",
                Path.Combine(Windows, "MEMORY.DMP"), Path.Combine(Windows, "Minidump")));

            foreach (Entry e in list) e.Admin = true;
            return list;
        }

        static bool UpdatePending()
        {
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key)) return k != null;
        }

        public static List<Entry> Safe(string drive)
        {
            var list = new List<Entry>();

            var temp = new Entry { Id = "temp", Name = "Archivos temporales", Detail = "Restos que dejan los programas. Solo los de hace más de 2 días." };
            temp.Targets.Add(new Target(L("Temp"), 48));
            list.Add(temp);

            list.Add(Chromium("Chrome", "chrome", L(@"Google\Chrome\User Data")));
            list.Add(Chromium("Edge", "msedge", L(@"Microsoft\Edge\User Data")));
            list.Add(Chromium("Brave", "brave", L(@"BraveSoftware\Brave-Browser\User Data")));
            list.Add(Chromium("Vivaldi", "vivaldi", L(@"Vivaldi\User Data")));
            list.Add(Chromium("Opera", "opera", L(@"Opera Software\Opera Stable"), L(@"Opera Software\Opera GX Stable")));

            Entry firefox = Make("firefox", "Caché de Firefox", BrowserDetail,
                Dirs(L(@"Mozilla\Firefox\Profiles")).Select(p => Path.Combine(p, "cache2")).ToArray());
            firefox.Process = "firefox"; firefox.ProcessName = "Firefox";
            list.Add(firefox);

            list.Add(App("Discord", "Discord", R("discord")));
            list.Add(App("Slack", "slack", R("Slack")));
            Entry code = App("Visual Studio Code", "Code", R("Code"));
            code.Targets.Add(new Target(R(@"Code\CachedData")));
            code.Targets.Add(new Target(R(@"Code\CachedExtensionVSIXs")));
            list.Add(code);

            list.Add(Make("shaders", "Caché gráfica", "La crean los juegos y programas 3D. Se vuelve a generar al abrirlos.",
                L("D3DSCache"), L(@"NVIDIA\DXCache"), L(@"NVIDIA\GLCache"), L(@"AMD\DxCache"), L(@"AMD\DxcCache")));

            list.Add(Make("crash", "Informes de errores", "Copias de programas que se cerraron de golpe.",
                L("CrashDumps"), L(@"Microsoft\Windows\WER\ReportArchive"), L(@"Microsoft\Windows\WER\ReportQueue")));

            var updaters = Dirs(Local, "*-updater").Select(p => Path.Combine(p, "pending")).ToList();
            updaters.Add(L(@"Ollama\updates_v2"));
            list.Add(Make("updaters", "Instaladores de actualizaciones", "Actualizaciones de programas ya descargadas. Se bajan de nuevo si hacen falta.", updaters.ToArray()));

            list.Add(Make("devcache", "Caché de herramientas de programación", "Paquetes descargados por npm, pip, Yarn y NuGet. Se bajan de nuevo si hacen falta.",
                L(@"npm-cache\_cacache"), L(@"pip\cache"), L(@"Yarn\Cache"), L(@"NuGet\v3-cache")));

            list.AddRange(AdminEntries());
            return OnDrive(drive, list);
        }

        const string BrowserDetail = "Copias de páginas visitadas. No borra contraseñas, sesiones ni historial.";
        static readonly string[] ChromiumCaches = { "Cache", "Code Cache", "GPUCache" };

        static Entry Chromium(string name, string process, params string[] roots)
        {
            var paths = new List<string>();
            foreach (string root in roots)
            {
                foreach (string c in ChromiumCaches) paths.Add(Path.Combine(root, c));
                foreach (string profile in Dirs(root))
                {
                    string folder = Path.GetFileName(profile);
                    if (folder != "Default" && !folder.StartsWith("Profile ") && folder != "Guest Profile") continue;
                    foreach (string c in ChromiumCaches) paths.Add(Path.Combine(profile, c));
                }
            }
            Entry e = Make(process, "Caché de " + name, BrowserDetail, paths.ToArray());
            e.Process = process; e.ProcessName = name;
            return e;
        }

        static Entry App(string name, string process, string root)
        {
            Entry e = Make(process, "Caché de " + name, "Copias temporales. No borra tu cuenta ni tus mensajes o archivos.",
                ChromiumCaches.Select(c => Path.Combine(root, c)).ToArray());
            e.Process = process; e.ProcessName = name;
            return e;
        }

        // ---------- Tal vez ya no lo necesites ----------

        public static List<Entry> Maybe(string drive)
        {
            var list = new List<Entry>();

            list.Add(new Entry
            {
                Id = "bin", Name = "Papelera de reciclaje", Detail = "Lo que ya habías eliminado. Al vaciarla no se puede recuperar.",
                Kind = Kind.RecycleBin, AskFirst = true
            });

            Entry clip = Make("clipchamp", "Proyectos de Clipchamp", "Incluye tus proyectos y videos sin exportar. No se pueden recuperar.",
                L(@"Packages\Clipchamp.Clipchamp_yxz26nhyzhsrt\LocalState\EBWebView"));
            clip.AskFirst = true; clip.Process = "Clipchamp"; clip.ProcessName = "Clipchamp";
            list.Add(clip);

            Entry ollama = Make("ollama", "Modelos de IA de Ollama", "Modelos descargados. Si creaste alguno propio, se pierde.",
                U(@".ollama\models"));
            ollama.AskFirst = true; ollama.Process = "ollama"; ollama.ProcessName = "Ollama";
            list.Add(ollama);

            list.Add(Make("hf", "Modelos de IA de Hugging Face", "Modelos descargados por programas de voz o texto. Se bajan de nuevo al usarlos.",
                U(@".cache\huggingface\hub")));

            Entry android = Make("android", "Emulador de Android", "Teléfonos virtuales de Android Studio. Para usarlos hay que descargarlos otra vez.",
                L(@"Android\Sdk\system-images"));
            android.Process = "studio64"; android.ProcessName = "Android Studio";
            list.Add(android);

            list.Add(Make("gradle", "Descargas de Gradle y Maven", "Librerías de proyectos Java y Android. El próximo proyecto tardará más en abrir.",
                U(@".gradle\caches"), U(@".m2\repository")));

            list.Add(Make("nuget", "Paquetes de NuGet", "Librerías de proyectos .NET. Se bajan de nuevo al compilar.", U(@".nuget\packages")));
            list.Add(Make("playwright", "Navegadores de Playwright", "Navegadores para pruebas automáticas. Hay que instalarlos otra vez para usarlos.", L("ms-playwright")));

            foreach (Entry e in list) e.MinSize = 10 * MB;

            string old = Path.Combine(SystemDrive, "Windows.old");
            Entry previous = Make("old", "Versión anterior de Windows", "Se elimina desde Archivos temporales, en la configuración de Windows.", old);
            previous.Kind = Kind.OpenOnly;
            previous.OpenUri = "ms-settings:storagesense";
            previous.OpenLabel = "Abrir configuración";
            list.Add(previous);
            return OnDrive(drive, list);
        }

        // ---------- Descargas ----------

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token);

        public static string DownloadsFolder()
        {
            try { return SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero); }
            catch (Exception) { return ""; } // el perfil no tiene carpeta de Descargas
        }

        /// Grande, sin cambios desde hace días y guardado de verdad en el disco.
        static bool IsForgotten(FileInfo f, long minSize, int days)
        {
            DateTime limit = DateTime.Now.AddDays(-days);
            return f.Length >= minSize && f.CreationTime < limit && f.LastWriteTime < limit
                && Cleaner.OnDisk(f) > 0 && !Cleaner.IsLink(f);
        }

        /// Un archivo o carpeta del usuario: siempre va a la Papelera.
        public static Entry Recycle(string path, long size, string detail)
        {
            Entry e = Make("file", Path.GetFileName(path), detail, path);
            e.Kind = Kind.Recycle;
            e.KnownSize = size;
            if (Guard.InCloud(path))
            {
                e.AskFirst = true;
                e.Warning = "Está en OneDrive: también se borrará de la nube y de tus otros equipos.";
            }
            return e;
        }

        public static string Date(DateTime d) { return d.ToString("d 'de' MMMM 'de' yyyy", Ui.Spanish); }

        public static List<Entry> OldDownloads(string drive)
        {
            var list = new List<Entry>();
            string folder = DownloadsFolder();
            if (!IsOn(drive, folder) || !Directory.Exists(folder)) return list;
            try
            {
                foreach (FileInfo f in new DirectoryInfo(folder).GetFiles()
                    .Where(f => IsForgotten(f, 20 * MB, 30))
                    .OrderByDescending(f => f.Length).Take(30))
                    list.Add(Recycle(f.FullName, f.Length, "En Descargas desde el " + Date(f.CreationTime) + "."));

                foreach (DirectoryInfo d in new DirectoryInfo(folder).GetDirectories())
                {
                    if (Cleaner.IsLink(d) || Guard.WhyNot(d.FullName) != null) continue;
                    DateTime newest;
                    long size = Cleaner.Survey(d.FullName, out newest);
                    if (size >= 20 * MB && newest < DateTime.UtcNow.AddDays(-30))
                        list.Add(Recycle(d.FullName, size, "Carpeta de Descargas, sin cambios desde el " + Date(newest.ToLocalTime()) + "."));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        // ---------- Archivos grandes ----------

        // Solo tipos que suelen ser del usuario: nada de datos internos de programas o juegos.
        static readonly HashSet<string> BigTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".img", ".msi"
        };
        static readonly HashSet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "Recovery",
            "System Volume Information", "steamapps", "Riot Games", "Epic Games", "XboxGames", "WindowsApps", "node_modules"
        };

        public static List<Entry> BigFiles(string drive, Func<bool> cancelled)
        {
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RegistryKey app in InstalledPrograms())
            {
                // Una ruta mal formada en el registro solo significa que no se excluye.
                string location = ((app.GetValue("InstallLocation") as string) ?? "").Trim('"', ' ').Replace('/', '\\').TrimEnd('\\');
                if (location.Length > 3) skip.Add(location);
            }
            skip.Add(DownloadsFolder().TrimEnd('\\')); // tiene su propia sección

            var found = new List<FileInfo>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(drive));
            while (pending.Count > 0 && !cancelled())
            {
                FileSystemInfo[] children;
                try { children = pending.Pop().GetFileSystemInfos(); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                // Una carpeta con librerías .dll es un programa, aunque no esté registrado.
                if (children.Any(c => c.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) continue;
                foreach (FileSystemInfo child in children)
                {
                    if (Cleaner.IsLink(child)) continue;
                    var dir = child as DirectoryInfo;
                    if (dir != null)
                    {
                        bool hidden = dir.Name[0] == '$' || dir.Name[0] == '.' || (dir.Attributes & FileAttributes.System) != 0;
                        if (!hidden && !SkippedFolders.Contains(dir.Name) && !skip.Contains(dir.FullName)) pending.Push(dir);
                    }
                    else if (BigTypes.Contains(child.Extension) && IsForgotten((FileInfo)child, 100 * MB, 90)) found.Add((FileInfo)child);
                }
            }
            return found.Where(f => Guard.WhyNot(f.FullName) == null).OrderByDescending(f => f.Length).Take(40)
                .Select(f => Recycle(f.FullName, f.Length, "Del " + Date(f.LastWriteTime) + ", en " + f.DirectoryName)).ToList();
        }

        // ---------- Programas ----------

        /// Disco donde está instalado un programa: quitarlo solo libera espacio ahí.
        static char DriveOf(RegistryKey app)
        {
            foreach (string value in new[] { "InstallLocation", "DisplayIcon", "UninstallString" })
            {
                string p = ((app.GetValue(value) as string) ?? "").Trim().TrimStart('"');
                if (p.Length > 2 && p[1] == ':') return char.ToUpperInvariant(p[0]);
            }
            return char.ToUpperInvariant(SystemDrive[0]);
        }

        public static IEnumerable<RegistryKey> InstalledPrograms()
        {
            const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey list = root.OpenSubKey(path))
                    {
                        if (list == null) continue;
                        foreach (string name in list.GetSubKeyNames())
                            using (RegistryKey app = list.OpenSubKey(name))
                                if (app != null) yield return app;
                    }
        }

        public static List<Entry> BigPrograms(string drive)
        {
            string[] essential = { "Microsoft Edge", "Microsoft Visual C++", "Microsoft Windows Desktop Runtime", "NVIDIA", "AMD Software", "Intel" };
            var found = new Dictionary<string, Entry>();

            foreach (RegistryKey app in InstalledPrograms())
            {
                string title = app.GetValue("DisplayName") as string;
                object kb = app.GetValue("EstimatedSize");
                object system = app.GetValue("SystemComponent");
                if (string.IsNullOrEmpty(title) || !(kb is int) || (system is int && (int)system == 1)) continue;
                if (essential.Any(x => title.StartsWith(x, StringComparison.OrdinalIgnoreCase)) || title.Contains("WebView2")) continue;
                if (DriveOf(app) != char.ToUpperInvariant(drive[0])) continue;
                long size = (uint)(int)kb * 1024L;
                if (size < 300 * MB) continue;
                found[title] = new Entry
                {
                    Id = "app", Name = title, Detail = "Si ya no lo usas, desinstálalo desde la configuración de Windows.",
                    Kind = Kind.OpenOnly, KnownSize = size,
                    OpenUri = "ms-settings:appsfeatures", OpenLabel = "Desinstalar…"
                };
            }
            return found.Values.OrderByDescending(e => e.KnownSize).Take(10).ToList();
        }
    }
}
