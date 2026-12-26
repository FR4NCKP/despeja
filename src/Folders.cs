// Carpetas: cuáles no se pueden borrar, cuánto ocupa cada una y cuáles quedaron de programas desinstalados.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Despeja
{
    /// Decide qué se puede mover a la Papelera. Se consulta al mostrar el botón y otra vez justo antes de mover.
    public static class Guard
    {
        static readonly HashSet<string> SystemRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows", "Windows.old", "Recovery", "Boot", "EFI", "PerfLogs", "System Volume Information", "Documents and Settings", "MSOCache", "OneDriveTemp"
        };
        static readonly HashSet<string> ProgramRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "XboxGames"
        };

        static readonly string AppData = Path.GetDirectoryName(Clean(Catalog.Local) ?? @"C:\x\x") ?? "";
        static readonly List<string> Personal = PersonalFolders();
        static readonly List<string> Users = new[] { Catalog.Profile, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }
            .Select(Clean).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        static readonly List<string> Installed = InstallFolders();
        static readonly List<string> Clouds = new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
            .Select(n => Clean(Environment.GetEnvironmentVariable(n))).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static string Clean(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                path = path.Trim().Trim('"').Replace('/', '\\');
                return Path.IsPathRooted(path) && path.Length > 2 && path[1] == ':' ? Path.GetFullPath(path).TrimEnd('\\') : null;
            }
            catch (Exception) { return null; } // el registro puede traer rutas mal escritas
        }

        /// ¿Es la misma carpeta o está dentro de ella?
        static bool Inside(string path, string folder)
        {
            return (path + "\\").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static List<string> PersonalFolders()
        {
            var list = new List<string> { Catalog.Profile, Catalog.Local, Catalog.Roaming, Path.Combine(Path.GetDirectoryName(Clean(Catalog.Local) ?? "") ?? "", "LocalLow") };
            foreach (Environment.SpecialFolder f in new[]
            {
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.CommonDocuments
            }) list.Add(Environment.GetFolderPath(f));
            list.Add(Catalog.DownloadsFolder());
            foreach (string cloud in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }) list.Add(Environment.GetEnvironmentVariable(cloud));
            return list.Select(Clean).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static List<string> InstallFolders()
        {
            var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RegistryKey app in Catalog.InstalledPrograms())
            {
                string folder = Clean(app.GetValue("InstallLocation") as string);
                if (folder == null)
                {
                    string icon = Clean(((app.GetValue("DisplayIcon") as string) ?? "").Split(',')[0]);
                    folder = icon == null ? null : Path.GetDirectoryName(icon);
                }
                // Un registro mal hecho puede decir que el programa vive en C:\ o en tu usuario: no sirve.
                if (folder == null || folder.Length < 4 || Personal.Any(p => Inside(p, folder))) continue;
                list.Add(folder.TrimEnd('\\'));
            }
            return list.ToList();
        }

        public static bool InCloud(string path)
        {
            string p = Clean(path);
            return p != null && Clouds.Any(c => Inside(p, c));
        }

        /// Ajustes y datos que guardan los programas: AppData y las carpetas que empiezan con punto (.ssh, .gradle).
        public static bool HoldsSettings(string path)
        {
            string p = Clean(path);
            if (p == null) return false;
            return InAppData(p) || Users.Any(u => Inside(p, u) && p.Substring(u.Length).StartsWith("\\."));
        }

        static bool InAppData(string path)
        {
            string p = Clean(path);
            return p != null && AppData.Length > 3 && Inside(p, AppData);
        }

        /// null si se puede mover a la Papelera; si no, el motivo para mostrarlo.
        public static string WhyNot(string path)
        {
            const string system = "Es parte de Windows.";
            string p = Clean(path);
            if (p == null) return system;
            // Windows quita los puntos y espacios finales: "foo." terminaría siendo "foo", otra carpeta.
            if (!p.Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "Tiene un nombre que Windows confunde con otro.";
            string[] parts = p.Split('\\');
            if (parts.Length < 2) return system;

            if (parts[1].StartsWith("$") || SystemRoots.Contains(parts[1])) return system;
            if (Inside(p, Catalog.Windows)) return system;
            if (ProgramRoots.Contains(parts[1])) return "Aquí se instalan los programas. Quítalos desde la configuración de Windows.";

            try
            {
                FileAttributes a = File.GetAttributes(@"\\?\" + p);
                if ((a & FileAttributes.Directory) != 0 && Cleaner.IsLink(new DirectoryInfo(p))) return "Es un enlace a otra carpeta.";
                if ((a & FileAttributes.System) != 0 && (a & FileAttributes.Hidden) != 0) return system;
            }
            catch (IOException) { return "Ya no existe."; }
            catch (UnauthorizedAccessException) { return "Windows no permite tocarla."; }

            foreach (string user in Users)
            {
                string all = Path.GetDirectoryName(user);
                if (all == null || all.Length < 4) continue;
                if (p.Equals(all, StringComparison.OrdinalIgnoreCase)) return "Aquí están las carpetas de cada usuario.";
                if (Inside(p, all) && !Users.Any(u => Inside(p, u))) return "Es de otro usuario o la comparten todos.";
                if (Inside(p, Path.Combine(user, Path.GetFileName(p))) && Path.GetFileName(p).StartsWith("ntuser", StringComparison.OrdinalIgnoreCase)) return system;
            }
            if (Personal.Any(f => Inside(f, p))) return "Es una carpeta principal de tu usuario. Entra para ver qué hay dentro.";

            if (InAppData(p))
            {
                string[] rest = p.Substring(AppData.Length).Trim('\\').Split('\\');
                string first = rest.Length > 1 ? rest[1].ToLowerInvariant() : "";
                if (first == "microsoft" || first == "packages") return "La usan Windows y sus aplicaciones.";
                if (first == "temp") return "Límpiala desde Archivos temporales.";
                if (first == "programs") return "Aquí se instalan los programas. Quítalos desde la configuración de Windows.";
            }
            if (Installed.Any(i => Inside(p, i))) return "Es de un programa instalado. Quítalo desde la configuración de Windows.";
            if (Installed.Any(i => Inside(i, p))) return "Contiene programas instalados.";
            return null;
        }
    }

    /// Una carpeta, o un archivo grande, con lo que ocupa.
    public class Node
    {
        public string Name;
        public Node Parent;
        public bool IsFolder;
        public long Size;
        public readonly List<Node> Children = new List<Node>();

        public string Path { get { return Parent == null ? Name : System.IO.Path.Combine(Parent.Path, Name); } }

        /// Ya no está en el disco: se descuenta de las carpetas que la contenían.
        public void Remove()
        {
            Parent.Children.Remove(this);
            for (Node n = Parent; n != null; n = n.Parent) n.Size -= Size;
        }

        const long BigFile = 10L << 20; // los menores se suman a su carpeta sin guardarse uno por uno

        /// Mide el disco completo. Devuelve null si se canceló.
        public static Node Measure(string drive, Func<bool> cancelled, Action<long> progress)
        {
            var root = new Node { Name = drive, IsFolder = true };
            var queue = new ConcurrentStack<KeyValuePair<Node, DirectoryInfo>>();
            queue.Push(new KeyValuePair<Node, DirectoryInfo>(root, new DirectoryInfo(@"\\?\" + drive)));
            int pending = 1;
            long total = 0;

            ThreadStart work = delegate
            {
                KeyValuePair<Node, DirectoryInfo> item;
                while (Volatile.Read(ref pending) > 0 && !cancelled())
                {
                    if (!queue.TryPop(out item)) { Thread.Sleep(1); continue; }
                    long own = 0;
                    foreach (FileSystemInfo child in Cleaner.Children(item.Value))
                    {
                        if (Cleaner.IsLink(child)) continue;
                        var dir = child as DirectoryInfo;
                        if (dir != null)
                        {
                            var node = new Node { Name = dir.Name, Parent = item.Key, IsFolder = true };
                            item.Key.Children.Add(node);
                            Interlocked.Increment(ref pending);
                            queue.Push(new KeyValuePair<Node, DirectoryInfo>(node, dir));
                            continue;
                        }
                        long size = Cleaner.OnDisk((FileInfo)child);
                        own += size;
                        if (size >= BigFile) item.Key.Children.Add(new Node { Name = child.Name, Parent = item.Key, Size = size });
                    }
                    item.Key.Size = own;
                    progress(Interlocked.Add(ref total, own));
                    Interlocked.Decrement(ref pending);
                }
            };
            Task[] workers = Enumerable.Range(0, 4).Select(i => Task.Factory.StartNew(() => work(), TaskCreationOptions.LongRunning)).ToArray();
            Task.WaitAll(workers);
            if (cancelled()) return null;
            Sum(root);
            return root;
        }

        static long Sum(Node node)
        {
            foreach (Node child in node.Children) if (child.IsFolder) node.Size += Sum(child);
            node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
            return node.Size;
        }
    }

    public static class Leftovers
    {
        const int Days = 60;

        // Carpetas de Windows o de herramientas que no aparecen en la lista de programas instalados.
        static readonly HashSet<string> Known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Packages", "Programs", "Temp", "Google", "Mozilla", "Apple", "Adobe", "NVIDIA", "AMD", "Intel", "Realtek", "npm", "npm-cache", "pip",
            "NuGet", "Yarn", "pnpm", "Android", "ms-playwright", "VirtualStore", "ConnectedDevicesPlatform", "Comms", "Publishers",
            "PlaceholderTileLogoFolder", "PeerDistRepub", "CrashDumps", "D3DSCache", "Sun", "Oracle", "Python", "Docker", "Identities"
        };

        static string Plain(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", ""); }

        /// Todo nombre que delate un programa presente: ante la duda, la carpeta no se muestra.
        static HashSet<string> PresentNames()
        {
            var raw = new List<string>();
            foreach (RegistryKey app in Catalog.InstalledPrograms())
            {
                foreach (string value in new[] { "DisplayName", "Publisher" }) raw.Add(app.GetValue(value) as string);
                raw.Add(Path.GetFileName(app.Name));
                raw.AddRange(((app.GetValue("InstallLocation") as string) ?? "").Split('\\', '/').Skip(1));
            }
            using (RegistryKey store = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                if (store != null) raw.AddRange(store.GetSubKeyNames().Select(n => n.Split('_')[0]));

            foreach (Environment.SpecialFolder menu in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
                raw.AddRange(Shortcuts(Environment.GetFolderPath(menu)));

            string epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (Directory.Exists(epic))
                foreach (string file in Directory.GetFiles(epic, "*.item"))
                    try
                    {
                        foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"(?:DisplayName|AppName|MandatoryAppFolderName)\"\\s*:\\s*\"([^\"]+)\"")) raw.Add(m.Groups[1].Value);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }

            raw.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', '\\'));
            foreach (Process p in Process.GetProcesses()) { raw.Add(p.ProcessName); p.Dispose(); }

            var names = new HashSet<string>();
            foreach (string text in raw)
            {
                if (string.IsNullOrEmpty(text)) continue;
                names.Add(Plain(text));
                foreach (string word in Regex.Split(text, "[^A-Za-z0-9]+")) names.Add(Plain(word));
            }
            names.RemoveWhere(n => n.Length < 4);
            return names;
        }

        static IEnumerable<string> Shortcuts(string folder)
        {
            if (!Directory.Exists(folder)) yield break;
            foreach (FileSystemInfo child in Cleaner.Children(new DirectoryInfo(folder)))
            {
                if (Cleaner.IsLink(child)) continue;
                yield return Path.GetFileNameWithoutExtension(child.Name);
                var sub = child as DirectoryInfo;
                if (sub != null) foreach (string s in Shortcuts(sub.FullName)) yield return s;
            }
        }

        public static List<Entry> Find(string drive)
        {
            var list = new List<Entry>();
            HashSet<string> present = null;
            List<string> covered = Catalog.Safe(drive).Concat(Catalog.Maybe(drive)).SelectMany(e => e.Targets).Select(t => t.Path + "\\").ToList();
            string low = Path.Combine(Path.GetDirectoryName(Catalog.Local.TrimEnd('\\')) ?? "", "LocalLow");

            foreach (string root in new[] { Catalog.Local, Catalog.Roaming, low })
            {
                if (!Catalog.IsOn(drive, root) || !Directory.Exists(root)) continue;
                foreach (FileSystemInfo child in Cleaner.Children(new DirectoryInfo(root)))
                {
                    if (!(child is DirectoryInfo) || Cleaner.IsLink(child) || Known.Contains(child.Name) || child.Name.StartsWith(".")) continue;
                    if (covered.Any(c => c.StartsWith(child.FullName + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                    if (present == null) present = PresentNames();
                    string name = Plain(child.Name);
                    if (name.Length < 3 || present.Any(n => n.Contains(name) || name.Contains(n))) continue;

                    DateTime newest;
                    long size = Cleaner.Survey(child.FullName, out newest);
                    if (size < 50L << 20 || newest > DateTime.UtcNow.AddDays(-Days) || Guard.WhyNot(child.FullName) != null) continue;
                    Entry e = Catalog.Recycle(child.FullName, size, "Sin cambios desde el " + Catalog.Date(newest.ToLocalTime()) + ".");
                    e.AskFirst = true;
                    e.Warning = "Puede tener partidas guardadas o ajustes de ese programa.";
                    list.Add(e);
                }
            }
            return list;
        }
    }
}
