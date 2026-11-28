using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Json = System.Collections.Generic.Dictionary<string, object>;

static partial class Launcher
{
    internal static readonly string StandaloneProfile = Path.Combine(DataDir, "Perfil-0.4.0");
    static readonly string Engine = Path.Combine(DataDir, "Motor");
    static readonly string DownloadPage = "https://www.curseforge.com";
    static Json Catalog = ReadResourceJson("catalog.json");
    static readonly string InstallerUrl =
        "https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.265/neoforge-21.1.265-installer.jar";

    sealed class MissingComponents : Exception
    {
        internal readonly List<Json> Files;
        internal string DownloadStatus;
        internal MissingComponents(List<Json> files) : base("Faltan " + files.Count + " archivos del modpack.") { Files = files; }
    }

    static Json ReadResourceJson(string name)
    {
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name), Utf8))
            return Parser.Deserialize<Json>(reader.ReadToEnd());
    }

    static string ComponentPath(string profile, Json item)
    {
        string file = S(item, "file");
        if (S(item, "folder") == "shaderpacks") return Path.Combine(profile, "shaderpacks", file);
        return Path.Combine(profile, file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "resourcepacks" : "mods", file);
    }

    static string Hash(string path, int length)
    {
        using (var data = File.OpenRead(path))
        using (HashAlgorithm algorithm = length == 64 ? (HashAlgorithm) SHA256.Create() : SHA1.Create())
            return BitConverter.ToString(algorithm.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    static bool ValidFile(string path, string digest, bool checkExisting)
    {
        return File.Exists(path) && new FileInfo(path).Length > 0 &&
            (!checkExisting || digest == "" || Hash(path, digest.Length).Equals(digest, StringComparison.OrdinalIgnoreCase));
    }

    static int CheckComponents(string profile)
    {
        var entries = Objects(Catalog, "files").ToList();
        var missing = entries.Where(item => !ValidFile(ComponentPath(profile, item), S(item, "sha1"), true)).ToList();
        if (missing.Count != 0) throw new MissingComponents(missing);
        var exact = new HashSet<string>(entries.Select(item => S(item, "file")), StringComparer.OrdinalIgnoreCase);
        var extra = Directory.GetFiles(Path.Combine(profile, "mods"), "*.jar").Select(Path.GetFileName).FirstOrDefault(file => !exact.Contains(file));
        if (extra != null) throw new InvalidOperationException("Hay un mod adicional en tu perfil: " + extra + ".");
        return entries.Count;
    }

    static void InstallConfig(string profile)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("overrides.zip"))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var file in archive.Entries)
            {
                if (file.Name == "") continue;
                string target = SafePath(profile, file.FullName);
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                file.ExtractToFile(target, false);
            }
        }
    }

    static string SafePath(string root, string relative)
    {
        string absolute = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!absolute.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("El paquete contiene una ruta inválida.");
        return absolute;
    }

    static WebClient NewClient()
    {
        var client = new WebClient();
        client.Headers[HttpRequestHeader.UserAgent] = "CreateIndustrial-Launcher/2.0 (Windows; perfil 0.4.0)";
        return client;
    }

    static string GetText(string url)
    {
        using (var client = NewClient()) return client.DownloadString(url);
    }

    static void Fetch(string url, string path, string digest, bool verifyCache = false, Action<string> download = null)
    {
        if (ValidFile(path, digest, verifyCache)) return;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Dirección de descarga inválida.");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            if (download != null) download(temp);
            else using (var client = NewClient()) client.DownloadFile(url, temp);
            if (!ValidFile(temp, digest, true)) throw new IOException("Falló la comprobación de " + Path.GetFileName(path) + ".");
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { Cleanup(temp); }
    }

    static bool CopyVerified(string source, string target, string digest)
    {
        if (!ValidFile(source, digest, true)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.Copy(source, temp);
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }
        finally { Cleanup(temp); }
        return true;
    }

    static bool AllowedDownloadHost(Uri url)
    {
        if (url == null || url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "") return false;
        return url.Host == "cdn.modrinth.com" || url.Host == "edge.forgecdn.net" ||
            url.Host == "mediafilez.forgecdn.net" || url.Host == "media.forgecdn.net";
    }

    static string DirectComponentUrl(Json item)
    {
        string direct = S(item, "directUrl");
        Uri uri;
        return Uri.TryCreate(direct, UriKind.Absolute, out uri) && AllowedDownloadHost(uri) ? direct : "";
    }

    static void DownloadComponent(Uri url, string path)
    {
        for (int redirects = 0; redirects <= 4 && AllowedDownloadHost(url); redirects++)
        {
            var request = WebRequest.CreateHttp(url);
            request.UserAgent = "CreateIndustrial-Launcher/2.3";
            request.AllowAutoRedirect = false;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    if ((response.ContentType ?? "").StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("El enlace muestra una página en vez del archivo.");
                    using (var source = response.GetResponseStream())
                    using (var target = File.Create(path))
                        source.CopyTo(target);
                    return;
                }
                int status = (int)response.StatusCode;
                string location = response.Headers[HttpResponseHeader.Location];
                if (status < 300 || status >= 400 || string.IsNullOrEmpty(location) ||
                    !Uri.TryCreate(url, location, out url)) break;
            }
        }
        throw new IOException("La redirección no pertenece al servicio de descarga previsto.");
    }

    static void InstallMods(string profile, string cachedProfile, string downloads, Action<string> report, bool allowNetwork,
        string installedProfile = "")
    {
        var files = Objects(Catalog, "files").ToList();
        var needed = new List<Json>();
        foreach (var file in files)
        {
            string destination = ComponentPath(profile, file);
            string digest = S(file, "sha1");
            if (ValidFile(destination, digest, true)) continue;
            object embedded;
            if (file.TryGetValue("authMenuBytes", out embedded) && embedded is byte[])
            {
                WriteUpdateFile(destination, (byte[])embedded);
                continue;
            }
            if (installedProfile != "" && CopyVerified(ComponentPath(installedProfile, file), destination, digest)) continue;
            if (cachedProfile != "" && CopyVerified(ComponentPath(cachedProfile, file), destination, digest)) continue;
            if (downloads != "" && CopyVerified(Path.Combine(downloads, S(file, "file")), destination, digest)) continue;
            needed.Add(file);
        }
        string downloadStatus = "";
        if (allowNetwork && needed.Count > 0)
        {
            foreach (var item in needed)
            {
                string url = DirectComponentUrl(item);
                if (url == "") continue;
                report("Descargando " + S(item, "name") + ".");
                try
                {
                    Fetch(url, ComponentPath(profile, item), S(item, "sha1"), true,
                        path => DownloadComponent(new Uri(url), path));
                }
                catch (WebException ex)
                {
                    downloadStatus = "El enlace de descarga puede estar temporalmente inaccesible.";
                    if (ex.Response != null) ex.Response.Dispose();
                }
                catch (IOException ex) { downloadStatus = ex.Message; }
            }
        }
        try { CheckComponents(profile); }
        catch (MissingComponents ex) { ex.DownloadStatus = downloadStatus; throw; }
    }

    static void EnsureJava(string engine)
    {
        try { FindJava(engine); return; }
        catch (IOException) { }
        string runtime = Path.Combine(engine, "java");
        Directory.CreateDirectory(runtime);
        string metadata = GetText("https://api.adoptium.net/v3/assets/latest/21/hotspot?architecture=x64&image_type=jre&os=windows&vendor=eclipse");
        var builds = Parser.Deserialize<List<Json>>(metadata);
        var package = Map(Map(builds.First(), "binary"), "package");
        string digest = S(package, "checksum");
        if (!Regex.IsMatch(digest, @"\A[0-9a-fA-F]{64}\z")) throw new IOException("No se pudo verificar la descarga de Java 21.");
        string zip = Path.Combine(engine, "java-21.zip");
        Fetch(S(package, "link"), zip, digest, true);
        using (var archive = ZipFile.OpenRead(zip))
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.Name == "") continue;
                string target = SafePath(runtime, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, true);
            }
        }
        FindJava(engine);
        Cleanup(zip);
    }

    static void EnsureVanilla(string engine, Action<string> report)
    {
        string marker = Path.Combine(engine, "vanilla-" + GameVersion + ".ok");
        string version = Path.Combine(engine, "versions", GameVersion, GameVersion + ".json");
        if (File.Exists(marker) && File.Exists(version)) return;

        report("Preparando Minecraft " + GameVersion + "…");
        var list = Parser.Deserialize<Json>(GetText("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"));
        var info = Objects(list, "versions").FirstOrDefault(v => S(v, "id") == GameVersion);
        if (info == null) throw new IOException("El catálogo oficial no devolvió Minecraft " + GameVersion + ".");
        Fetch(S(info, "url"), version, S(info, "sha1"), true);
        var vanilla = ReadJson(version);
        var binary = Map(Map(vanilla, "downloads"), "client");
        Fetch(S(binary, "url"), Path.ChangeExtension(version, ".jar"), S(binary, "sha1"));
        var artifactList = Objects(vanilla, "libraries").Where(Allowed)
            .Select(lib => Map(Map(lib, "downloads"), "artifact"))
            .Where(artifact => S(artifact, "path") != "" && S(artifact, "url") != "").ToArray();
        string libraries = Path.Combine(engine, "libraries");
        Parallel.ForEach(artifactList, new ParallelOptions { MaxDegreeOfParallelism = 8 }, item =>
            Fetch(S(item, "url"), SafePath(libraries, S(item, "path")), S(item, "sha1")));
        string assets = Path.Combine(engine, "assets");
        var index = Map(vanilla, "assetIndex");
        string indexPath = Path.Combine(assets, "indexes", S(index, "id") + ".json");
        Fetch(S(index, "url"), indexPath, S(index, "sha1"));
        var digests = Map(ReadJson(indexPath), "objects").Values.OfType<Json>()
            .Select(o => S(o, "hash")).Distinct().Where(hash => Regex.IsMatch(hash, @"\A[0-9a-f]{40}\z")).ToArray();
        int done = 0;
        Parallel.ForEach(digests, new ParallelOptions { MaxDegreeOfParallelism = 10 }, hash => {
            string part = hash.Substring(0, 2) + "/" + hash;
            Fetch("https://resources.download.minecraft.net/" + part, SafePath(Path.Combine(assets, "objects"), part), hash);
            int number = System.Threading.Interlocked.Increment(ref done);
            if (number % 100 == 0) report("Recursos de Minecraft: " + number + "/" + digests.Length);
        });
        var logger = Map(Map(Map(vanilla, "logging"), "client"), "file");
        if (S(logger, "url") != "")
            Fetch(S(logger, "url"), SafePath(Path.Combine(assets, "log_configs"), S(logger, "id")), S(logger, "sha1"));
        File.WriteAllText(marker, GameVersion, Utf8);
    }

    static void EnsureLoader(string engine, Action<string> report)
    {
        string marker = Path.Combine(engine, LoaderVersion + ".ok");
        string versionFile = Path.Combine(engine, "versions", LoaderVersion, LoaderVersion + ".json");
        if (File.Exists(marker) && File.Exists(versionFile)) return;
        report("Instalando NeoForge 21.1.265…");
        string installer = Path.Combine(engine, "neoforge-21.1.265-installer.jar");
        string digest = GetText(InstallerUrl + ".sha256").Trim().Split(' ')[0];
        if (!Regex.IsMatch(digest, @"\A[0-9a-fA-F]{64}\z")) throw new IOException("No se pudo verificar el instalador de NeoForge.");
        Fetch(InstallerUrl, installer, digest, true);
        string profiles = Path.Combine(engine, "launcher_profiles.json");
        if (!File.Exists(profiles)) File.WriteAllText(profiles, "{\"profiles\":{}}", Utf8);
        string java = Path.Combine(Path.GetDirectoryName(FindJava(engine)), "java.exe");
        string[] commands = { "--installClient", "--install-client" };
        foreach (string command in commands)
        {
            var installerStart = new ProcessStartInfo {
                FileName = java, Arguments = "-jar \"" + installer + "\" " + command + " \"" + engine + "\"",
                WorkingDirectory = engine, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = Process.Start(installerStart))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15 * 60 * 1000))
                    throw new IOException("NeoForge sigue preparando sus archivos. Intenta de nuevo cuando acabe.");
                string logs = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(engine, "instalacion-neoforge.log"), logs, Utf8);
                if (process.ExitCode == 0 && File.Exists(versionFile))
                {
                    File.WriteAllText(marker, LoaderVersion, Utf8);
                    return;
                }
                if (logs.IndexOf("recognized", StringComparison.OrdinalIgnoreCase) < 0 &&
                    logs.IndexOf("unknown option", StringComparison.OrdinalIgnoreCase) < 0) break;
            }
        }
        throw new IOException("NeoForge no terminó la instalación. Revisa Motor\\instalacion-neoforge.log e inténtalo otra vez.");
    }

    internal static LaunchPlan PrepareStandalone(string name, int ram, string downloads, Action<string> report,
        string privateProfile = null, bool allowNetwork = true, bool write = true)
    {
        if (!NickPattern.IsMatch(name)) throw new ArgumentException("Escribe un nombre de 3 a 16 caracteres con letras, números o guion bajo.");
        string profile = privateProfile ?? StandaloneProfile;
        string cached = FindProfile(true);
        PreparePackUpdates(profile, cached, downloads, report, allowNetwork);
        InstallMods(profile, cached, downloads, report, allowNetwork);
        if (File.Exists(Path.Combine(Engine, LoaderVersion + ".ok")))
            return Prepare(profile, name, ram, write, privateProfile, Engine);
        if (cached != "")
        {
            string installedEngine = Path.GetFullPath(Path.Combine(cached, "..", "..", "Install"));
            try { return Prepare(profile, name, ram, write, privateProfile, installedEngine); }
            catch (IOException) { if (!allowNetwork) throw; }
        }
        if (!allowNetwork) throw new IOException("No se encontró un motor existente para la prueba local.");
        Directory.CreateDirectory(Engine);
        report("Buscando o instalando Java 21…");
        EnsureJava(Engine);
        EnsureVanilla(Engine, report);
        EnsureLoader(Engine, report);
        return Prepare(profile, name, ram, write, privateProfile, Engine);
    }

    internal static void Explain(Form owner, Exception exception)
    {
        var missing = exception as MissingComponents;
        if (missing == null)
        {
            string message = exception.GetBaseException().Message;
            MessageBox.Show(owner, message, "Create Industrial", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using (var dialog = new Form { Text = "Archivos que requieren descarga manual", Width = 718, Height = 434,
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
        {
            var hint = new Label {
                Text = "Abre la ficha del archivo, descárgalo en Descargas y vuelve a pulsar Jugar.\n" +
                    "Se comprueba que cada archivo coincida con la versión del modpack.\n" + missing.DownloadStatus,
                Dock = DockStyle.Top, Height = 83, Padding = new Padding(12, 10, 12, 4)
            };
            var list = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10) };
            foreach (var file in missing.Files) list.Items.Add(S(file, "name") + " · " + S(file, "file"));
            list.SelectedIndex = 0;
            var open = new Button { Text = "Abrir ficha del archivo", Dock = DockStyle.Bottom, Height = 40 };
            open.Click += (sender, args) => {
                if (list.SelectedIndex < 0) return;
                var item = missing.Files[list.SelectedIndex];
                string page = S(item, "page");
                if (page.StartsWith(DownloadPage + "/", StringComparison.Ordinal) ||
                    page.StartsWith("https://modrinth.com/", StringComparison.Ordinal))
                    Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            };
            list.DoubleClick += (s, e) => open.PerformClick();
            dialog.Controls.Add(list); dialog.Controls.Add(open); dialog.Controls.Add(hint);
            dialog.ShowDialog(owner);
        }
    }
}

sealed class StandaloneWindow : Form
{
    readonly TextBox name = new TextBox();
    readonly NumericUpDown memory = new NumericUpDown();
    readonly Label message = new Label();
    readonly Label version = new Label();
    readonly Button play = new Button();
    readonly Button choose = new Button();
    readonly ProgressBar busy = new ProgressBar();
    string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    static readonly Color Brass = Color.FromArgb(255, 189, 113);
    static readonly Color Ink = Color.FromArgb(248, 241, 232);
    static readonly Color Muted = Color.FromArgb(192, 181, 169);
    static readonly Color Surface = Color.FromArgb(43, 39, 35);
    static readonly Color Field = Color.FromArgb(56, 50, 44);

    public StandaloneWindow()
    {
        Text = "Create Industrial";
        ClientSize = new Size(664, 451);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(23, 21, 19);
        ForeColor = Ink;
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;

        Place(this, new Panel { BackColor = Brass }, 28, 27, 4, 65);
        AddLabel(this, "Create Industrial", 45, 22, 579, 51, 29, Ink, FontStyle.Bold);
        version.ForeColor = Brass;
        Place(this, version, 48, 75, 572, 24);
        UpdateVersion();

        var card = new Panel { BackColor = Surface };
        Place(this, card, 28, 120, 608, 230);
        AddLabel(card, "Nombre de jugador", 20, 15, 330, 24, 10, Ink, FontStyle.Bold);
        AddLabel(card, "Memoria para Minecraft (GB)", 380, 15, 208, 24, 10, Ink, FontStyle.Bold);
        name.BackColor = Field;
        name.ForeColor = Ink;
        name.BorderStyle = BorderStyle.FixedSingle;
        name.MaxLength = 16;
        name.AccessibleName = "Nombre de jugador";
        string savedName = Path.Combine(Launcher.DataDir, "jugador.txt");
        if (File.Exists(savedName)) name.Text = File.ReadAllText(savedName, Launcher.Utf8).Trim();
        Place(card, name, 20, 44, 336, 26);
        memory.Minimum = 3; memory.Maximum = 16; memory.Value = 3.5m;
        memory.DecimalPlaces = 1; memory.Increment = 0.5m;
        memory.AccessibleName = "Memoria para Minecraft en GB";
        memory.BackColor = Field;
        memory.ForeColor = Ink;
        Place(card, memory, 380, 44, 208, 26);

        AddLabel(card, "Usa el mismo nombre al volver al servidor.", 20, 78, 336, 38, 9, Muted);
        AddLabel(card, "3,5 GB con 8 GB de RAM total", 380, 78, 208, 38, 9, Muted);
        StyleButton(card, play, "Jugar", 20, 132, 367, Brass, Color.FromArgb(30, 24, 18));
        StyleButton(card, choose, "Buscar archivos", 403, 132, 185, Field, Ink);
        AddLabel(card, "El launcher comprueba las actualizaciones al abrirse.", 20, 192, 565, 24, 9, Muted);
        choose.Click += ChooseDownloads;
        message.Text = "Listo para jugar.";
        message.ForeColor = Muted;
        message.AutoEllipsis = true;
        Place(this, message, 31, 365, 602, 42);
        busy.Style = ProgressBarStyle.Marquee;
        busy.MarqueeAnimationSpeed = 25;
        busy.Visible = false;
        Place(this, busy, 31, 416, 602, 5);
        play.Click += Play;
        AcceptButton = play;
    }

    void UpdateVersion()
    {
        string installed = Launcher.InstalledPackVersion();
        version.Text = "Minecraft 1.21.1  ·  NeoForge" + (installed == "" ? "" : "  ·  Modpack " + installed);
    }

    static void Place(Control parent, Control item, int x, int y, int width, int height)
    {
        item.SetBounds(x, y, width, height);
        parent.Controls.Add(item);
    }

    static void AddLabel(Control parent, string title, int x, int y, int width, int height, float size, Color ink, FontStyle style = FontStyle.Regular)
    {
        Place(parent, new Label { Text = title, ForeColor = ink, Font = new Font("Segoe UI", size, style) }, x, y, width, height);
    }

    static void StyleButton(Control parent, Button button, string title, int x, int y, int width, Color background, Color ink)
    {
        button.Text = title;
        button.BackColor = background;
        button.ForeColor = ink;
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        Place(parent, button, x, y, width, 49);
    }

    void ChooseDownloads(object sender, EventArgs args)
    {
        using (var selector = new FolderBrowserDialog { Description = "Selecciona la carpeta de tus mods descargados", SelectedPath = downloads })
        {
            if (selector.ShowDialog(this) != DialogResult.OK) return;
            downloads = selector.SelectedPath;
            message.Text = "Carpeta seleccionada: " + downloads;
        }
    }

    async void Play(object sender, EventArgs args)
    {
        play.Enabled = choose.Enabled = name.Enabled = memory.Enabled = false;
        busy.Visible = true;
        string selectedName = name.Text.Trim();
        int selectedRam = (int)(memory.Value * 1024);
        var progress = new Progress<string>(status => { if (!IsDisposed) message.Text = status; });
        message.Text = "Comprobando el perfil.";
        Launcher.LaunchPlan plan = null;
        FileStream gameLock = null;
        try
        {
            Directory.CreateDirectory(Launcher.StandaloneProfile);
            gameLock = new FileStream(Path.Combine(Launcher.StandaloneProfile, "jugando.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            plan = await Task.Run(() => Launcher.PrepareStandalone(selectedName, selectedRam, downloads, ((IProgress<string>)progress).Report));
            UpdateVersion();
            File.WriteAllText(Path.Combine(Launcher.DataDir, "jugador.txt"), selectedName, Launcher.Utf8);
            var start = new ProcessStartInfo {
                FileName = plan.Java, WorkingDirectory = plan.Profile, Arguments = "\"@" + plan.ArgFile + "\"",
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var process = Process.Start(start))
            {
                message.Text = "Minecraft está iniciando.";
                busy.Visible = false;
                int exit = await Task.Run(() => { process.WaitForExit(); return process.ExitCode; });
                if (!IsDisposed)
                    message.Text = exit == 0 ? "Minecraft se cerró." : "Minecraft se cerró con un error. Consulta los logs del perfil.";
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                message.Text = "Puedes volver a pulsar Jugar para reintentar.";
                Launcher.Explain(this, ex);
            }
        }
        finally
        {
            if (plan != null) Launcher.Cleanup(plan.ArgFile);
            if (gameLock != null) gameLock.Dispose();
            if (!IsDisposed)
            {
                busy.Visible = false;
                play.Enabled = choose.Enabled = name.Enabled = memory.Enabled = true;
            }
        }
    }
}

