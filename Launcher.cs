using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Json = System.Collections.Generic.Dictionary<string, object>;

static partial class Launcher
{
    internal static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CreateIndustrialLauncher");
    internal static readonly string DefaultInstances = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "curseforge", "minecraft", "Instances");
    internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly JavaScriptSerializer Parser = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    static readonly Json Empty = new Json();
    static readonly Regex NickPattern = new Regex(@"\A[A-Za-z0-9_]{3,16}\z");
    static readonly Regex Placeholder = new Regex(@"\$\{([^}]+)\}");
    static readonly Json Pack = ReadPack();
    internal static readonly string GameVersion = S(Map(Pack, "minecraft"), "version");
    internal static readonly string LoaderVersion = S(Objects(Map(Pack, "minecraft"), "modLoaders").First(), "id");

    public sealed class LaunchPlan
    {
        public string Profile, Java, ArgFile;
        public List<string> Arguments;
        public int Entries;
    }

    [STAThread]
    static int Main(string[] args)
    {
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
        System.Net.ServicePointManager.DefaultConnectionLimit = 12;
        if (args.Length == 3 && args[0] == "--sondeo-autonomo")
        {
            try
            {
                var plan = PrepareStandalone("JugadorPrueba", 4096, "", delegate {}, args[1], false, true);
                File.WriteAllLines(args[2], new[] { plan.Java, plan.ArgFile }, Utf8);
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[2], ex.GetBaseException().Message, Utf8); return 1; }
        }
        if (args.Length == 3 && args[0] == "--verificar-autonomo")
        {
            try
            {
                var plan = PrepareStandalone("JugadorPrueba", 4096, "", delegate {},
                    args[1], false, false);
                File.WriteAllText(args[2], "OK. " + plan.Entries + " componentes verificados. Perfil autónomo: " +
                    plan.Profile + ". Java: " + plan.Java, Utf8);
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[2], ex.GetBaseException().Message, Utf8); return 1; }
        }
        if (args.Length == 2 && args[0] == "--verificar")
        {
            try
            {
                var plan = Prepare(FindProfile(), "JugadorPrueba", 4096, false);
                File.WriteAllText(args[1], string.Format(
                    "OK. {0} componentes; Minecraft {1}; {2}; {3} argumentos; Java: {4}",
                    plan.Entries, GameVersion, LoaderVersion, plan.Arguments.Count, plan.Java), Utf8);
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[1], ex.Message, Utf8); return 1; }
        }
        if (args.Length == 4 && args[0] == "--sondeo")
        {
            try
            {
                var plan = Prepare(args[1], "JugadorPrueba", 4096, true, args[2]);
                File.WriteAllText(args[3], plan.Java + Environment.NewLine + plan.ArgFile, Utf8);
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(args[3], ex.Message, Utf8); return 1; }
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new StandaloneWindow());
        return 0;
    }

    static Json ReadPack()
    {
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("pack.json"), Utf8))
            return Parser.Deserialize<Json>(reader.ReadToEnd());
    }

    static Json ReadJson(string path)
    {
        if (!File.Exists(path)) throw new IOException("Falta " + Path.GetFileName(path) + ". Importa el modpack en CurseForge y deja que termine la instalación.");
        return Parser.Deserialize<Json>(File.ReadAllText(path, Utf8));
    }

    static Json Map(Json data, string key)
    {
        object v;
        return data.TryGetValue(key, out v) ? v as Json ?? Empty : Empty;
    }
    static string S(Json data, string key)
    {
        object v;
        return data.TryGetValue(key, out v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    }
    static IEnumerable<object> Values(Json data, string key)
    {
        object v;
        if (!data.TryGetValue(key, out v) || v is string) return Enumerable.Empty<object>();
        var sequence = v as System.Collections.IEnumerable;
        return sequence == null ? Enumerable.Empty<object>() : sequence.Cast<object>();
    }
    static IEnumerable<Json> Objects(Json data, string key) { return Values(data, key).OfType<Json>(); }

    internal static string FindProfile(bool compatible = false)
    {
        if (!Directory.Exists(DefaultInstances)) return "";
        var candidates = Directory.GetDirectories(DefaultInstances)
            .Where(path => Path.GetFileName(path).StartsWith("Create Industrial", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (string path in candidates)
        {
            try
            {
                var profile = ReadJson(Path.Combine(path, "minecraftinstance.json"));
                if (compatible ? S(profile, "gameVersion") == GameVersion &&
                        S(Map(profile, "baseModLoader"), "name") == LoaderVersion :
                        S(Map(profile, "manifest"), "version") == S(Pack, "version"))
                    return path;
            }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
        return "";
    }

    static string Existing(string path, string reason)
    {
        if (!File.Exists(path)) throw new IOException(reason + ": " + Path.GetFileName(path));
        return path;
    }

    static int ValidatePack(Json profile, string path)
    {
        if (S(profile, "gameVersion") != GameVersion || S(Map(profile, "baseModLoader"), "name") != LoaderVersion)
            throw new InvalidOperationException("Este perfil no usa Minecraft " + GameVersion + " y " + LoaderVersion + ".");
        var installed = Objects(profile, "installedAddons").ToLookup(mod => S(mod, "addonID"));
        var required = Objects(Pack, "files").ToArray();
        var exactJars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        foreach (var entry in required)
        {
            string project = S(entry, "projectID"), file = S(entry, "fileID");
            var resolved = installed[project].FirstOrDefault(mod => S(Map(mod, "installedFile"), "id") == file);
            if (resolved == null) { missing.Add("proyecto " + project); continue; }
            string name = S(Map(resolved, "installedFile"), "fileName");
            string folder = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "resourcepacks" : "mods";
            if (string.IsNullOrEmpty(name) || Path.GetFileName(name) != name || !File.Exists(Path.Combine(path, folder, name)))
                missing.Add(S(resolved, "name"));
            else if (folder == "mods")
                exactJars.Add(name);
        }
        if (missing.Count > 0)
            throw new InvalidOperationException("Faltan archivos de la versión 0.4.0: " + string.Join(", ", missing.Take(5)) + ". Importa el ZIP incluido.");
        var extra = Directory.GetFiles(Path.Combine(path, "mods"), "*.jar").Select(Path.GetFileName)
            .Where(file => !exactJars.Contains(file)).ToArray();
        if (extra.Length != 0)
            throw new InvalidOperationException("El perfil tiene mods adicionales: " + string.Join(", ", extra.Take(3)) + ". Usa el perfil 0.4.0 importado desde el ZIP incluido.");
        foreach (var config in new[] {
            @"config\ftbquests\quests\chapters\bienvenida.snbt",
            @"kubejs\data\create_industrial\recipe\bandera_del_peru.json",
            @"kubejs\data\create\recipe\sequenced_assembly\precision_mechanism.json",
            "options.txt" })
            Existing(Path.Combine(path, config), "Falta configuración del modpack");
        return required.Length;
    }

    static string FindJava(string install)
    {
        var candidates = new List<string>();
        string runtime = Path.Combine(install, "java");
        if (Directory.Exists(runtime))
        {
            foreach (string dir in new[] { "java-runtime-delta", "Jre_21" })
                candidates.Add(Path.Combine(runtime, dir, "bin", "javaw.exe"));
            candidates.AddRange(Directory.GetFiles(runtime, "javaw.exe", SearchOption.AllDirectories));
        }
        string javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome)) candidates.Add(Path.Combine(javaHome, "bin", "javaw.exe"));
        foreach (string java in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string release = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(java), "..", "release"));
            if (File.Exists(java) && File.Exists(release) &&
                Regex.IsMatch(File.ReadAllText(release), @"(?m)^JAVA_VERSION=""21(?:[.""]|$)") &&
                Regex.IsMatch(File.ReadAllText(release), @"(?m)^OS_ARCH=""(?:amd64|x86_64)"""))
                return java;
        }
        throw new IOException("No encontré Java 21 de 64 bits. Instala el runtime de Java 21 con CurseForge o define JAVA_HOME.");
    }

    static bool Allowed(Json entry)
    {
        if (!entry.ContainsKey("rules") || entry["rules"] == null) return true;
        bool enabled = false;
        foreach (var rule in Objects(entry, "rules"))
        {
            var os = Map(rule, "os");
            string name = S(os, "name"), arch = S(os, "arch"), version = S(os, "version");
            if ((name != "" && name != "windows") ||
                (arch != "" && arch != "x86_64" && arch != "amd64" && arch != "x64") ||
                (version != "" && !Regex.IsMatch(Environment.OSVersion.Version.ToString(), version)) ||
                Map(rule, "features").Count != 0) continue;
            enabled = S(rule, "action") == "allow";
        }
        return enabled;
    }

    static IEnumerable<string> LaunchArguments(Json version, string section)
    {
        foreach (var entry in Values(Map(version, "arguments"), section))
        {
            if (entry is string) { yield return (string)entry; continue; }
            var conditional = entry as Json;
            if (conditional == null || !Allowed(conditional)) continue;
            if (conditional["value"] is string) yield return (string)conditional["value"];
            else foreach (string v in Values(conditional, "value").OfType<string>()) yield return v;
        }
    }

    static string LibraryPath(string root, string relative)
    {
        string absolute = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!absolute.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Ruta de biblioteca no válida.");
        return Existing(absolute, "Falta una biblioteca del juego. Repara el perfil en CurseForge");
    }

    static List<string> Classpath(Json loader, Json vanilla, string libraries)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Objects(loader, "libraries").Concat(Objects(vanilla, "libraries")))
        {
            if (!Allowed(item)) continue;
            string name = S(item, "name");
            var parts = name.Split(':');
            if (parts.Length < 3) throw new InvalidOperationException("Coordenada de biblioteca inválida.");
            string classifier = parts.Length > 3 ? parts[3] : "";
            if (classifier.StartsWith("natives-", StringComparison.OrdinalIgnoreCase) &&
                classifier != "natives-windows") continue;
            string key = parts[0] + ":" + parts[1] + ":" + classifier;
            if (!seen.Add(key)) continue;
            string path = S(Map(Map(item, "downloads"), "artifact"), "path");
            if (path == "") throw new IOException("Sin ruta de biblioteca para " + name);
            paths.Add(LibraryPath(libraries, path));
        }
        return paths;
    }

    static string OfflineUuid(string name)
    {
        using (var md5 = MD5.Create())
        {
            var bytes = md5.ComputeHash(Utf8.GetBytes("OfflinePlayer:" + name));
            bytes[6] = (byte)((bytes[6] & 15) | 48);
            bytes[8] = (byte)((bytes[8] & 63) | 128);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
    }
    static string EscapeArg(string value)
    {
        if (value.Any(ch => ch == '\r' || ch == '\n' || ch == '\0')) throw new InvalidOperationException("Argumento de arranque no válido.");
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    internal static LaunchPlan Prepare(string profilePath, string nickname, int ram, bool write, string probeGamePath = null, string enginePath = null)
    {
        if (!NickPattern.IsMatch(nickname)) throw new ArgumentException("Usa un nombre de 3 a 16 caracteres, con letras, números o guion bajo.");
        if (string.IsNullOrWhiteSpace(profilePath)) throw new ArgumentException("Importa el modpack 0.4.0 en CurseForge o selecciona su carpeta.");
        string profile = Path.GetFullPath(profilePath);
        int entries = enginePath == null
            ? ValidatePack(ReadJson(Path.Combine(profile, "minecraftinstance.json")), profile)
            : CheckComponents(profile);
        string install = enginePath ?? Path.GetFullPath(Path.Combine(profile, "..", "..", "Install"));
        string libraryDir = Path.Combine(install, "libraries");
        string assets = Path.Combine(install, "assets");
        string vanillaPath = Path.Combine(install, "versions", GameVersion, GameVersion);
        string loaderPath = Path.Combine(install, "versions", LoaderVersion, LoaderVersion);
        var vanilla = ReadJson(vanillaPath + ".json");
        var loader = ReadJson(loaderPath + ".json");
        if (S(loader, "inheritsFrom") != GameVersion || S(loader, "mainClass") != "cpw.mods.bootstraplauncher.BootstrapLauncher")
            throw new InvalidOperationException("Los archivos de NeoForge no coinciden con la versión del pack.");
        var classpath = Classpath(loader, vanilla, libraryDir);
        string client = File.Exists(loaderPath + ".jar") ? loaderPath + ".jar" : Existing(vanillaPath + ".jar", "Falta Minecraft");
        classpath.Add(client);
        string assetIndex = S(Map(vanilla, "assetIndex"), "id");
        Existing(Path.Combine(assets, "indexes", assetIndex + ".json"), "Faltan los recursos de Minecraft");
        string java = FindJava(install);
        string launchData = probeGamePath == null ? DataDir : Path.Combine(probeGamePath, ".launcher");
        string natives = Path.Combine(launchData, "natives", LoaderVersion);
        var vars = new Dictionary<string, string> {
            { "auth_player_name", nickname }, { "auth_uuid", OfflineUuid(nickname) },
            { "auth_access_token", "0" }, { "clientid", "" }, { "auth_xuid", "" },
            { "user_type", "legacy" }, { "version_type", "release" },
            { "version_name", Path.GetFileNameWithoutExtension(client) }, { "game_directory", probeGamePath ?? profile },
            { "assets_root", assets }, { "assets_index_name", assetIndex },
            { "natives_directory", natives }, { "classpath", string.Join(";", classpath) }, { "classpath_separator", ";" },
            { "library_directory", libraryDir }, { "launcher_name", "CreateIndustrial" }, { "launcher_version", "1.0" }
        };
        Func<string, string> substitute = arg => Placeholder.Replace(arg, match => {
            string value;
            if (!vars.TryGetValue(match.Groups[1].Value, out value)) throw new InvalidOperationException("Argumento desconocido: " + match.Value);
            return value;
        });
        var args = new List<string> { "-Xms512M", "-Xmx" + ram + "M" };
        args.AddRange(LaunchArguments(vanilla, "jvm").Select(substitute));
        args.AddRange(LaunchArguments(loader, "jvm").Select(substitute));
        int moduleFlag = args.IndexOf("-p");
        if (moduleFlag >= 0)
            foreach (string entry in args[moduleFlag + 1].Split(';')) Existing(entry, "Falta un módulo de NeoForge");
        var logging = Map(Map(vanilla, "logging"), "client");
        string logConfig = Path.Combine(assets, "log_configs", S(Map(logging, "file"), "id"));
        if (File.Exists(logConfig) && S(logging, "argument") != "")
            args.Add(S(logging, "argument").Replace("${path}", logConfig));
        args.Add(S(loader, "mainClass"));
        args.AddRange(LaunchArguments(vanilla, "game").Select(substitute));
        args.AddRange(LaunchArguments(loader, "game").Select(substitute));

        string filePath = null;
        if (write)
        {
            Directory.CreateDirectory(natives);
            Directory.CreateDirectory(launchData);
            filePath = Path.Combine(launchData, "inicio-" + Guid.NewGuid().ToString("N") + ".args");
            File.WriteAllLines(filePath, args.Select(EscapeArg), Utf8);
        }
        return new LaunchPlan { Profile = profile, Java = java, ArgFile = filePath, Arguments = args, Entries = entries };
    }

    internal static void Cleanup(string path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

sealed class LauncherWindow : Form
{
    readonly TextBox nickname = new TextBox();
    readonly TextBox profile = new TextBox();
    readonly NumericUpDown memory = new NumericUpDown();
    readonly Button play = new Button();
    readonly Label status = new Label();
    readonly Color TextColor = Color.FromArgb(240, 231, 208);
    readonly Color MutedColor = Color.FromArgb(195, 181, 157);
    readonly Color PanelColor = Color.FromArgb(42, 42, 39);
    readonly Color Brass = Color.FromArgb(224, 174, 101);

    public LauncherWindow()
    {
        Text = "Create Industrial";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(616, 387);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(27, 28, 26);
        Font = new Font("Segoe UI", 10);
        ForeColor = TextColor;
        LabelAt("Create Industrial", 30, 21, 550, 46, 26, TextColor, FontStyle.Bold);
        LabelAt("0.4.0   /   Minecraft 1.21.1   /   NeoForge", 33, 74, 550, 28, 10, Brass);
        LabelAt("Nombre de jugador local", 33, 117, 320, 25, 11, TextColor);
        LabelAt("Memoria (GB)", 410, 117, 170, 25, 11, TextColor);
        nickname.SetBounds(33, 148, 342, 27);
        nickname.MaxLength = 16;
        nickname.Text = LoadName();
        StyleInput(nickname);
        memory.SetBounds(410, 148, 171, 27);
        memory.Minimum = 3; memory.Maximum = 16; memory.Value = 4;
        memory.BackColor = PanelColor; memory.ForeColor = TextColor; Controls.Add(memory);
        LabelAt("Carpeta del perfil de CurseForge", 33, 196, 510, 25, 11, TextColor);
        profile.SetBounds(33, 229, 440, 27);
        profile.Text = Launcher.FindProfile();
        StyleInput(profile);
        var browse = MakeButton("Buscar", 486, 226, 95, 32, PanelColor, TextColor);
        browse.Click += (sender, e) => {
            using (var dialog = new FolderBrowserDialog { Description = "Elige la carpeta del perfil Create Industrial 0.4.0", SelectedPath = profile.Text })
                if (dialog.ShowDialog(this) == DialogResult.OK) profile.Text = dialog.SelectedPath;
        };
        play = MakeButton("Jugar", 33, 279, 548, 43, Brass, Color.FromArgb(31, 26, 20));
        play.Click += StartGame;
        AcceptButton = play;
        status = LabelAt(profile.Text == "" ? "Primera vez: importa en CurseForge el modpack que acompaña al launcher." :
            "Modo local. Conserva tu nombre para seguir usando la misma identidad.", 33, 337, 548, 42, 9, MutedColor);
    }

    Label LabelAt(string content, int x, int y, int width, int height, float size, Color color, FontStyle style = FontStyle.Regular)
    {
        var label = new Label { Text = content, Font = new Font("Segoe UI", size, style), ForeColor = color };
        label.SetBounds(x, y, width, height); Controls.Add(label); return label;
    }
    Button MakeButton(string content, int x, int y, int width, int height, Color bg, Color fg)
    {
        var button = new Button { Text = content, BackColor = bg, ForeColor = fg, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        button.SetBounds(x, y, width, height); Controls.Add(button); return button;
    }
    void StyleInput(TextBox input) { input.BackColor = PanelColor; input.ForeColor = TextColor; input.BorderStyle = BorderStyle.FixedSingle; Controls.Add(input); }
    static string LoadName()
    {
        try { return File.ReadAllText(Path.Combine(Launcher.DataDir, "jugador.txt"), Launcher.Utf8).Trim(); }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    async void StartGame(object sender, EventArgs e)
    {
        play.Enabled = false;
        status.Text = "Buscando Java y comprobando los 38 componentes…";
        string path = profile.Text.Trim(), name = nickname.Text.Trim();
        int ram = (int)memory.Value * 1024;
        Launcher.LaunchPlan plan = null;
        try
        {
            plan = await System.Threading.Tasks.Task.Run(() => Launcher.Prepare(path, name, ram, true));
            File.WriteAllText(Path.Combine(Launcher.DataDir, "jugador.txt"), name, Launcher.Utf8);
            var start = new ProcessStartInfo {
                FileName = plan.Java, WorkingDirectory = plan.Profile, Arguments = "\"@" + plan.ArgFile + "\"",
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            var minecraft = new Process { StartInfo = start, EnableRaisingEvents = true };
            string argumentFile = plan.ArgFile;
            minecraft.Exited += (o, eventArgs) => {
                int code = minecraft.ExitCode;
                Launcher.Cleanup(argumentFile);
                minecraft.Dispose();
                if (!IsDisposed && IsHandleCreated)
                    try { BeginInvoke((Action)(() => {
                        play.Enabled = true;
                        status.Text = code == 0 ? "Minecraft se cerró." : "Minecraft se cerró con un error. Consulta logs\\latest.log en el perfil.";
                    })); } catch (InvalidOperationException) { }
            };
            if (!minecraft.Start()) throw new IOException("Java no pudo abrir Minecraft.");
            status.Text = "Minecraft está iniciando. La primera carga puede tardar.";
        }
        catch (Exception ex)
        {
            if (plan != null) Launcher.Cleanup(plan.ArgFile);
            status.Text = "Revisa la instalación del perfil.";
            MessageBox.Show(this, ex.Message, "Create Industrial", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            play.Enabled = true;
        }
    }
}
