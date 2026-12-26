// Ventana y acciones.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;

[assembly: AssemblyTitle("Despeja")]
[assembly: AssemblyDescription("Libera espacio en tu disco")]
[assembly: AssemblyProduct("Despeja")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace Despeja
{
    public class Notifier : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Changed()
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
        }
    }

    public class Row : Notifier
    {
        public readonly Entry Entry;
        long size; string status = ""; bool confirming; bool working;

        public Row(Entry entry, long size) { Entry = entry; this.size = size; }

        public long Size { get { return size; } set { size = value; Changed(); } }
        public string Status { get { return status; } set { status = value; Changed(); } }
        public bool Confirming { get { return confirming; } set { confirming = value; Changed(); } }
        public bool Working { get { return working; } set { working = value; Changed(); } }

        public string Name { get { return Entry.Name; } }
        public string Detail { get { return Entry.Detail; } }
        public string SizeText { get { return Ui.Size(size); } }
        public string OpenLabel { get { return Entry.OpenLabel; } }
        public string TrashTip
        {
            get
            {
                if (Entry.Kind == Kind.Recycle) return "Mover a la Papelera";
                return Entry.Admin ? "Eliminar (Windows te pedirá permiso)" : "Eliminar";
            }
        }
        public string TrashName { get { return "Eliminar " + Name; } }
        public string FolderName { get { return "Ver " + Name + " en el Explorador"; } }

        public string Warning { get { return Entry.Warning; } }
        public string ConfirmLabel { get { return Entry.Kind == Kind.Recycle ? "Mover a la Papelera" : "Borrar para siempre"; } }

        protected static Visibility Vis(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }
        public Visibility StatusVis { get { return Vis(status != ""); } }
        public Visibility DetailVis { get { return Vis(!string.IsNullOrEmpty(Detail)); } }
        public Visibility WarningVis { get { return Vis(confirming && Warning != ""); } }
        public Visibility IconsVis { get { return Vis(!confirming && !working); } }
        public Visibility ConfirmVis { get { return Vis(confirming && !working); } }
        public Visibility WorkingVis { get { return Vis(working); } }
        public Visibility TrashVis { get { return Vis(Entry.Kind != Kind.OpenOnly && Entry.Kind != Kind.ViewOnly); } }
        public Visibility OpenVis { get { return Vis(Entry.Kind == Kind.OpenOnly); } }
        public Visibility FolderVis { get { return Vis(Entry.Targets.Count > 0 || Entry.Kind == Kind.RecycleBin); } }
    }

    /// Una fila de la vista de carpetas.
    public class FolderRow : Row
    {
        public readonly Node Node;
        readonly double share;

        public FolderRow(Node node, Entry entry, double share) : base(entry, node.Size) { Node = node; this.share = share; }

        public string Glyph { get { return Node.IsFolder ? "\uE8B7" : "\uE8A5"; } }
        public string EnterName { get { return "Entrar en " + Name; } }
        public Visibility EnterVis { get { return Vis(Node.IsFolder); } }
        public Visibility PlainVis { get { return Vis(!Node.IsFolder); } }
        public GridLength Share { get { return new GridLength(share, GridUnitType.Star); } }
        public GridLength Rest { get { return new GridLength(1 - share, GridUnitType.Star); } }
    }

    public class Crumb
    {
        public Node Node;
        public string Label { get { return Node.Name.TrimEnd('\\'); } }
        public string FullName { get { return "Ir a " + Node.Path; } }
        public Visibility ArrowVis { get { return Node.Parent == null ? Visibility.Collapsed : Visibility.Visible; } }
    }

    public class ModeTab : Notifier
    {
        bool selected;
        public string Label { get; set; }
        public bool Folders;
        public bool Selected { get { return selected; } set { selected = value; Changed(); } }
        public string FullName { get { return Label + (selected ? ", elegido" : ""); } }
    }

    public class DriveTab : Notifier
    {
        readonly DriveInfo info; bool selected;
        public DriveTab(DriveInfo info) { this.info = info; }
        public string Root { get { return info.Name; } }
        public bool Selected { get { return selected; } set { selected = value; Changed(); } }
        public string Label
        {
            get { return (info.VolumeLabel == "" ? "Disco local" : info.VolumeLabel) + " (" + Root.TrimEnd('\\') + ")"; }
        }
        public string FullName { get { return "Limpiar " + Label + (selected ? ", elegido" : ""); } }
    }

    public class Section : Notifier
    {
        public string Title { get; set; }
        public string Note { get; set; }
        public ObservableCollection<Row> Rows { get; private set; }
        public Visibility Vis { get { return Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed; } }

        public Section(string title, string note)
        {
            Title = title; Note = note;
            Rows = new ObservableCollection<Row>();
            Rows.CollectionChanged += delegate { Changed(); };
        }

        public void Insert(Row row)
        {
            int i = 0;
            while (i < Rows.Count && Rows[i].Size >= row.Size) i++;
            Rows.Insert(i, row);
        }
    }

    public class Ui
    {
        public static readonly CultureInfo Spanish = new CultureInfo("es");

        readonly Window window;
        readonly Section safe = new Section("Basura segura", "Se borra con un clic. Windows y tus programas la vuelven a crear si la necesitan.");
        readonly Section maybe = new Section("Tal vez ya no lo necesites", "Revisa antes de borrar: aquí hay cosas que quizá sigas usando.");
        readonly Section downloads = new Section("Descargas olvidadas", "Archivos y carpetas de más de 20 MB con más de un mes. Van a la Papelera, así que puedes recuperarlos.");
        readonly Section files = new Section("Archivos grandes y antiguos", "Videos, comprimidos e imágenes de disco sin cambios en 3 meses. Pueden ser personales: revísalos. Van a la Papelera.");
        readonly Section leftovers = new Section("Restos de programas", "No encontré instalado el programa de estas carpetas y llevan 2 meses sin cambios. Van a la Papelera.");
        readonly Section programs = new Section("Programas que más ocupan", "El tamaño es el que declara cada programa.");
        readonly Section[] sections;
        readonly List<DriveTab> drives = Catalog.Drives().Select(d => new DriveTab(d)).ToList();
        string drive = Catalog.SystemDrive;
        long freed;
        bool busy;
        bool cleaning;
        readonly ObservableCollection<Row> folders = new ObservableCollection<Row>();
        readonly ModeTab[] modes = { new ModeTab { Label = "Qué puedo borrar", Selected = true }, new ModeTab { Label = "Qué ocupa espacio", Folders = true } };
        Node tree;      // disco medido; null si hay que volver a medir
        Node here;      // carpeta abierta
        int treeId;
        bool emptying;  // se pidió vaciar la Papelera y falta confirmar
        int scanId; // cambiar de disco deja sin efecto el análisis anterior

        static void Main2(string[] args)
        {
            if (args.Length == 2 && args[0] == "--admin") { RunElevated(args[1].Split(',')); return; }
            new Application().Run(new Ui().window);
        }

        [STAThread]
        public static void Main(string[] args)
        {
            try { Main2(args); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Despeja", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        /// Copia con permiso de administrador: solo acepta identificadores de la lista fija, nunca rutas.
        static void RunElevated(string[] ids)
        {
            foreach (Entry e in Catalog.AdminEntries().Where(e => ids.Contains(e.Id)))
            {
                if (e.Id == "wu") Cleaner.DeleteWindowsUpdate(e.Targets);
                else Cleaner.Delete(e.Targets);
            }
        }

        public static string Size(long bytes)
        {
            double mb = bytes / 1048576.0;
            if (mb >= 1024) return (mb / 1024).ToString("0.0", Spanish) + " GB";
            return (mb >= 10 ? mb.ToString("0", Spanish) : mb.ToString("0.0", Spanish)) + " MB";
        }

        T Get<T>(string name) where T : class { return window.FindName(name) as T; }

        Ui()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("window.xaml"))
                window = (Window)XamlReader.Load(s);

            sections = new[] { safe, maybe, downloads, leftovers, files, programs };
            Get<ItemsControl>("Sections").ItemsSource = sections;
            foreach (DriveTab tab in drives) tab.Selected = tab.Root == drive;
            var tabs = Get<ItemsControl>("Drives");
            tabs.ItemsSource = drives;
            if (drives.Count < 2) tabs.Visibility = Visibility.Collapsed;
            Get<ItemsControl>("Modes").ItemsSource = modes;
            Get<ItemsControl>("Folders").ItemsSource = folders;
            window.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnClick));
            window.Loaded += async delegate { await Scan(); };
        }

        // ---------- Estado general ----------

        void Say(string text) { Get<TextBlock>("Message").Text = text; }

        void SetBusy(bool on)
        {
            busy = on;
            Get<ProgressBar>("Progress").Visibility = on ? Visibility.Visible : Visibility.Hidden;
            Get<Button>("Refresh").IsEnabled = !on;
            UpdateTotals();
        }

        void UpdateTotals()
        {
            var info = new DriveInfo(drive);
            long used = info.TotalSize - info.TotalFreeSpace;
            long junk = Math.Min(used, safe.Rows.Sum(r => r.Size));
            long review = Math.Min(used - junk, maybe.Rows.Concat(downloads.Rows).Concat(leftovers.Rows).Concat(files.Rows).Sum(r => r.Size));

            Get<TextBlock>("Free").Text = Size(info.AvailableFreeSpace);
            Get<TextBlock>("Total").Text = "libres de " + Size(info.TotalSize) + " en el disco " + drive.TrimEnd('\\');
            Get<ColumnDefinition>("UsedCol").Width = new GridLength(used - junk - review, GridUnitType.Star);
            Get<ColumnDefinition>("ReviewCol").Width = new GridLength(review, GridUnitType.Star);
            Get<ColumnDefinition>("JunkCol").Width = new GridLength(junk, GridUnitType.Star);
            Get<ColumnDefinition>("FreeCol").Width = new GridLength(info.TotalFreeSpace, GridUnitType.Star);
            Get<TextBlock>("JunkLegend").Text = "Basura segura " + Size(junk);
            Get<TextBlock>("ReviewLegend").Text = "Por revisar " + Size(review);

            var all = Get<Button>("CleanAll");
            all.IsEnabled = !busy && safe.Rows.Count > 0;
            all.Content = safe.Rows.Count > 0 ? "Eliminar basura segura (" + Size(junk) + ")" : "Sin basura segura";
        }

        // ---------- Análisis ----------

        async Task Scan()
        {
            int id = ++scanId;
            treeId++;
            tree = null;
            folders.Clear();
            Get<ItemsControl>("Crumbs").ItemsSource = null;
            string d = drive;
            string name = d.TrimEnd('\\');
            foreach (Section s in sections) s.Rows.Clear();
            SetBusy(true);
            Say("Analizando el disco " + name + "…");
            await Fill(id, safe, () => Catalog.Safe(d));
            await Fill(id, downloads, () => Catalog.OldDownloads(d));
            await Fill(id, programs, () => Catalog.BigPrograms(d));
            await Fill(id, maybe, () => Catalog.Maybe(d));
            await Fill(id, leftovers, () => Leftovers.Find(d));
            if (id == scanId) Say("Buscando archivos grandes en " + name + "…");
            await Fill(id, files, () => Catalog.BigFiles(d, () => id != scanId));
            if (id != scanId) return;
            Say(sections.Any(s => s != programs && s.Rows.Count > 0)
                ? "Análisis listo. Nada se borra hasta que pulses un icono de basura."
                : "Análisis listo. No encontré basura en " + name + ".");
            SetBusy(false);
            if (FolderMode) await MeasureTree();
        }

        // ---------- Vista de carpetas ----------

        bool FolderMode { get { return modes[1].Selected; } }

        async Task SwitchMode(ModeTab chosen)
        {
            foreach (ModeTab m in modes) m.Selected = m == chosen;
            Get<ItemsControl>("Sections").Visibility = FolderMode ? Visibility.Collapsed : Visibility.Visible;
            Get<StackPanel>("FolderView").Visibility = FolderMode ? Visibility.Visible : Visibility.Collapsed;
            Get<ScrollViewer>("Scroller").ScrollToTop();
            if (!FolderMode)
            {
                if (measuring) { treeId++; measuring = false; SetBusy(false); Say("Dejé de medir las carpetas."); }
                foreach (Section s in sections)
                    foreach (Row gone in s.Rows.Where(r => r.Entry.Kind == Kind.Recycle && !Exists(r.Entry)).ToList()) s.Rows.Remove(gone);
                UpdateTotals();
            }
            else if (tree == null && !busy) await MeasureTree(); // si hay un análisis en curso, él lo inicia al terminar
        }

        bool measuring;

        async Task MeasureTree()
        {
            int id = ++treeId;
            string d = drive;
            string name = d.TrimEnd('\\');
            long seen = 0;
            measuring = true;
            SetBusy(true);
            Say("Midiendo las carpetas de " + name + "…");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += delegate { if (id == treeId) Say("Midiendo las carpetas de " + name + "… " + Size(Interlocked.Read(ref seen))); };
            timer.Start();
            Node root;
            try { root = await Task.Run(() => Node.Measure(d, () => id != treeId, n => Interlocked.Exchange(ref seen, n))); }
            finally { timer.Stop(); }
            if (id != treeId || root == null) return;
            measuring = false;
            tree = root;
            SetBusy(false);
            Show(tree);
            Say("Entra en una carpeta para ver qué ocupa dentro.");
        }

        void Show(Node node)
        {
            here = node;
            folders.Clear();
            var path = new List<Crumb>();
            for (Node n = node; n != null; n = n.Parent) path.Insert(0, new Crumb { Node = n });
            Get<ItemsControl>("Crumbs").ItemsSource = path;

            const long small = 1L << 20;
            double biggest = node.Children.Count > 0 ? Math.Max(1, node.Children[0].Size) : 1;
            long shown = 0;
            foreach (Node child in node.Children.Where(c => c.Size >= small).Take(60))
            {
                string why = Guard.WhyNot(child.Path);
                if (child.Path.Equals(Catalog.Windows, StringComparison.OrdinalIgnoreCase)) why += " Ocupa algo menos de lo que se ve, porque reutiliza archivos.";
                Entry e = Catalog.Recycle(child.Path, child.Size, why ?? "");
                if (why != null) e.Kind = Kind.ViewOnly;
                e.AskFirst = true;
                if (e.Warning == "" && Guard.HoldsSettings(child.Path)) e.Warning = "Guarda datos de un programa: podrías perder sus ajustes o partidas.";
                folders.Add(new FolderRow(child, e, child.Size / biggest));
                shown += child.Size;
            }
            long rest = node.Size - shown;
            Get<TextBlock>("FolderRest").Text = node.Size < small ? "Esta carpeta está casi vacía, o Windows no permite medirla."
                : rest >= small ? "Además, " + Size(rest) + " en archivos y carpetas más pequeños." : "";
            Get<ScrollViewer>("Scroller").ScrollToTop();
        }

        static bool Exists(Entry e) { return e.Targets.Any(t => File.Exists(t.Path) || Directory.Exists(t.Path)); }

        async Task Fill(int id, Section section, Func<List<Entry>> source)
        {
            if (id != scanId) return;
            foreach (Entry entry in await Task.Run(source))
            {
                Entry e = entry;
                if (id != scanId) return;
                string d = drive;
                long size = await Task.Run(() => Measure(e, d));
                if (id != scanId) return;
                if (size < e.MinSize) continue;
                section.Insert(new Row(e, size));
                UpdateTotals();
            }
        }

        static long Measure(Entry e, string drive)
        {
            if (e.Kind == Kind.RecycleBin) return Cleaner.RecycleBinSize(drive);
            return e.KnownSize >= 0 ? e.KnownSize : Cleaner.Measure(e.Targets);
        }

        // ---------- Clics ----------

        async void OnClick(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            if (button == null) return;
            var row = button.DataContext as Row;
            string action = button.Tag as string;

            if (action == "open") { Open(row); return; }
            var mode = button.DataContext as ModeTab;
            if (mode != null)
            {
                if (cleaning || mode.Selected) return;
                HideBinButton();
                try { await SwitchMode(mode); }
                catch (Exception ex) { measuring = false; SetBusy(false); Say("Algo falló: " + ex.Message); }
                return;
            }
            var tab = button.DataContext as DriveTab;
            if (tab != null ? cleaning || tab.Selected : busy) return;
            if (action == "empty")
            {
                if (!emptying) { AskToEmpty(); return; }
                HideBinButton();
                action = "confirm";
                row = BinRow;
                if (row == null) return;
            }
            else HideBinButton();
            try
            {
                if (tab != null)
                {
                    foreach (DriveTab other in drives) other.Selected = other == tab;
                    drive = tab.Root;
                    await Scan();
                    return;
                }
                if (action == "refresh") { if (FolderMode) await MeasureTree(); else await Scan(); }
                else if (action == "enter") Show(((FolderRow)row).Node);
                else if (action == "crumb") Show(((Crumb)button.DataContext).Node);
                else if (action == "all") await CleanAll();
                else if (action == "cancel") row.Confirming = false;
                else if (action == "trash" && row.Entry.AskFirst)
                {
                    foreach (Row other in sections.SelectMany(s => s.Rows).Concat(folders)) other.Confirming = false;
                    row.Confirming = true;
                }
                else if (action == "trash" || action == "confirm")
                {
                    row.Confirming = false;
                    await Clean(new List<Row> { row });
                }
            }
            catch (Exception ex)
            {
                foreach (Row r in sections.SelectMany(s => s.Rows).Concat(folders)) r.Working = false;
                cleaning = false;
                measuring = false;
                Say("Algo falló: " + ex.Message);
                SetBusy(false);
            }
        }

        void Open(Row row)
        {
            try
            {
                if (row.Entry.OpenUri != null) Process.Start(row.Entry.OpenUri);
                else if (row.Entry.Kind == Kind.RecycleBin) Process.Start("explorer.exe", "shell:RecycleBinFolder");
                else
                {
                    string path = row.Entry.Targets.Select(t => t.Path).FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
                    if (path == null) { Say("Esa carpeta ya no existe."); return; }
                    Process.Start("explorer.exe", (File.Exists(path) ? "/select," : "") + "\"" + path + "\"");
                }
            }
            catch (Win32Exception ex) { Say("No se pudo abrir: " + ex.Message); }
        }

        // ---------- Vaciar la Papelera desde el aviso ----------

        Row BinRow { get { return maybe.Rows.FirstOrDefault(r => r.Entry.Kind == Kind.RecycleBin); } }

        void OfferToEmpty()
        {
            if (BinRow == null) return;
            var b = Get<Button>("EmptyBin");
            b.Content = "Vaciar ahora";
            b.Visibility = Visibility.Visible;
        }

        void AskToEmpty()
        {
            if (BinRow == null) { HideBinButton(); return; }
            emptying = true;
            Get<Button>("EmptyBin").Content = "Sí, vaciar";
            Say("Se borrará para siempre todo lo que hay en la Papelera (" + BinRow.SizeText + "), también lo que ya estaba.");
        }

        void HideBinButton()
        {
            emptying = false;
            Get<Button>("EmptyBin").Visibility = Visibility.Collapsed;
        }

        // ---------- Limpieza ----------

        Task CleanAll() { return Clean(safe.Rows.ToList()); }

        static bool IsRunning(string process)
        {
            if (process == null) return false;
            Process[] found = Process.GetProcessesByName(process);
            foreach (Process p in found) p.Dispose();
            return found.Length > 0;
        }

        async Task Clean(List<Row> rows)
        {
            cleaning = true;
            SetBusy(true);
            long before = freed;
            bool recycled = false;
            var admin = new List<Row>();

            foreach (Row row in rows)
            {
                Entry e = row.Entry;
                row.Status = "";
                if (IsRunning(e.Process)) { row.Status = "Cierra " + e.ProcessName + " y vuelve a intentarlo."; continue; }
                if (e.Admin) { admin.Add(row); continue; }

                row.Working = true;
                Say("Eliminando " + e.Name + "…");
                if (e.Kind == Kind.Recycle)
                {
                    bool ok = await Cleaner.Recycle(e.Targets[0].Path, new WindowInteropHelper(window).Handle);
                    row.Working = false;
                    if (!ok && Exists(e)) { row.Status = "No se pudo mover completo. Puede estar abierto en otro programa."; continue; }
                    recycled = true;
                    foreach (Section s in sections) s.Rows.Remove(row);
                    var folder = row as FolderRow;
                    if (folder != null) { folder.Node.Remove(); Show(here); }
                    continue;
                }
                if (e.Kind == Kind.RecycleBin)
                {
                    await Task.Run(() => Cleaner.EmptyRecycleBin(drive));
                    await Settle(row, 0);
                }
                else
                {
                    DeleteResult result = await Task.Run(() => Cleaner.Delete(e.Targets));
                    await Settle(row, result.Skipped);
                }
            }

            bool denied = false;
            if (admin.Count > 0)
            {
                Say("Windows te pedirá permiso para continuar…");
                foreach (Row row in admin) row.Working = true;
                string ids = string.Join(",", admin.Select(r => r.Entry.Id));
                denied = !await Task.Run(() => Elevate(ids));
                foreach (Row row in admin)
                {
                    if (denied) { row.Working = false; row.Status = "No se borró: faltó el permiso de administrador."; }
                    else await Settle(row, 0);
                }
            }

            if (!FolderMode) tree = null; // las carpetas cambiaron: se miden otra vez al volver a verlas
            if (recycled) { await RefreshBin(); OfferToEmpty(); }
            long gained = freed - before;
            if (gained > 0) Say("Liberaste " + Size(gained) + ". En total: " + Size(freed) + ".");
            else if (recycled) Say("Se movió a la Papelera. Vacíala para recuperar el espacio.");
            else Say("No se borró nada. Mira el aviso en la lista.");
            cleaning = false;
            SetBusy(false);
        }

        /// Vuelve a medir: lo que se anuncia como liberado es lo que de verdad ya no está.
        async Task Settle(Row row, int skipped)
        {
            long left = await Task.Run(() => Measure(row.Entry, drive));
            freed += Math.Max(0, row.Size - left);
            row.Working = false;
            if (left < row.Entry.MinSize) { safe.Rows.Remove(row); maybe.Rows.Remove(row); }
            else
            {
                row.Status = skipped > 0
                    ? "Queda esto porque otro programa lo está usando."
                    : "Queda esto: Windows no permitió borrarlo ahora.";
                row.Size = left;
            }
            UpdateTotals();
        }

        async Task RefreshBin()
        {
            Row old = maybe.Rows.FirstOrDefault(r => r.Entry.Kind == Kind.RecycleBin);
            Entry entry = old != null ? old.Entry : Catalog.Maybe(drive).First(e => e.Kind == Kind.RecycleBin);
            long size = await Task.Run(() => Measure(entry, drive));
            if (old != null) maybe.Rows.Remove(old);
            if (size >= entry.MinSize) maybe.Insert(new Row(entry, size));
        }

        static bool Elevate(string ids)
        {
            var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--admin " + ids);
            info.Verb = "runas";
            info.UseShellExecute = true;
            try { using (Process p = Process.Start(info)) { p.WaitForExit(); return true; } }
            catch (Win32Exception) { return false; } // el usuario dijo que no
        }
    }
}
