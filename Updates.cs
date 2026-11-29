using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Json = System.Collections.Generic.Dictionary<string, object>;

static partial class Launcher
{
    const string UpdateUrl = "https://raw.githubusercontent.com/raspachupingames-stack/create-industrial-launcher/main/updates/actualizacion.json";
    const int MaxUpdateBytes = 2 * 1024 * 1024;
    static PackUpdate remoteRelease;
    static bool checkedForUpdates;

    sealed class PackUpdate
    {
        internal string Envelope, Version;
        internal int Revision;
        internal Json Data;
    }

    static PackUpdate ReadUpdate(string envelope)
    {
        if (Utf8.GetByteCount(envelope) > MaxUpdateBytes) throw new IOException("El catálogo de actualizaciones es demasiado grande.");
        var wrapper = Parser.Deserialize<Json>(envelope);
        if (wrapper == null) throw new IOException("Falta el contenido de la actualización.");
        byte[] payload = Convert.FromBase64String(S(wrapper, "payload"));
        byte[] signature = Convert.FromBase64String(S(wrapper, "signature"));
        var key = ReadResourceJson("firma-publica.json");
        using (var verifier = new RSACryptoServiceProvider())
        {
            verifier.PersistKeyInCsp = false;
            verifier.ImportParameters(new RSAParameters {
                Modulus = Convert.FromBase64String(S(key, "modulus")),
                Exponent = Convert.FromBase64String(S(key, "exponent"))
            });
            if (!verifier.VerifyData(payload, CryptoConfig.MapNameToOID("SHA256"), signature))
                throw new IOException("La firma de la actualización no es válida.");
        }
        string encoding = S(wrapper, "encoding");
        if (encoding == "gzip")
        {
            try
            {
                using (var compressed = new MemoryStream(payload))
                using (var gzip = new GZipStream(compressed, CompressionMode.Decompress))
                using (var decoded = new MemoryStream())
                {
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (decoded.Length + read > 8 * 1024 * 1024)
                            throw new IOException("El contenido de la actualización es demasiado grande.");
                        decoded.Write(buffer, 0, read);
                    }
                    payload = decoded.ToArray();
                }
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("El contenido comprimido de la actualización no es válido.", ex);
            }
        }
        else if (encoding != "")
            throw new IOException("La codificación de la actualización no es válida.");
        var data = Parser.Deserialize<Json>(Utf8.GetString(payload));
        int revision;
        if (data == null || S(data, "protocol") != "1" || S(data, "minecraft") != GameVersion ||
            S(data, "loader") != LoaderVersion || !int.TryParse(S(data, "revision"), out revision) || revision < 1 ||
            !Regex.IsMatch(S(data, "version"), @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
            throw new IOException("La actualización requiere una versión distinta del launcher.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>();
        foreach (var file in Objects(data, "files"))
        {
            string name = S(file, "file");
            string id = S(file, "id");
            if (!Regex.IsMatch(name, @"\A[^\\/:\x00-\x1f]+\.(jar|zip)\z") ||
                !Regex.IsMatch(S(file, "page"), @"\Ahttps://www\.curseforge\.com/minecraft/[^/]+/[^/]+/files/" + Regex.Escape(id) + @"\z") ||
                !Regex.IsMatch(id, @"\A[1-9][0-9]*\z") || !Regex.IsMatch(S(file, "project"), @"\A[1-9][0-9]*\z") ||
                !Regex.IsMatch(S(file, "sha1"), @"\A[0-9a-f]{40}\z") || !names.Add(name) || !ids.Add(id))
                throw new IOException("El catálogo de mods de la actualización no es válido.");
        }
        var textures = Objects(data, "texturePacks").ToArray();
        foreach (var file in textures)
        {
            string name = S(file, "file");
            if (!Regex.IsMatch(name, @"\A[^\\/:\x00-\x1f]+\.zip\z") ||
                !Regex.IsMatch(S(file, "page"), @"\Ahttps://modrinth\.com/resourcepack/[a-z0-9-]+/version/[A-Za-z0-9]+\z") ||
                !DirectComponentUrl(file).StartsWith("https://cdn.modrinth.com/", StringComparison.Ordinal) ||
                !Regex.IsMatch(S(file, "sha1"), @"\A[0-9a-f]{40}\z") || !names.Add(name))
                throw new IOException("El catálogo de texturas de la actualización no es válido.");
        }
        if (textures.Length > 0)
            data["files"] = Objects(data, "files").Concat(textures).ToArray();
        var shaders = Objects(data, "shaderPacks").ToArray();
        foreach (var file in shaders)
        {
            string name = S(file, "file");
            if (!Regex.IsMatch(name, @"\A[^\\/:\x00-\x1f]+\.zip\z") ||
                !Regex.IsMatch(S(file, "page"), @"\Ahttps://modrinth\.com/shader/[a-z0-9-]+/version/[A-Za-z0-9]+\z") ||
                !DirectComponentUrl(file).StartsWith("https://cdn.modrinth.com/", StringComparison.Ordinal) ||
                !Regex.IsMatch(S(file, "sha1"), @"\A[0-9a-f]{40}\z") || !names.Add(name))
                throw new IOException("El catálogo de shaders de la actualización no es válido.");
            file["folder"] = "shaderpacks";
        }
        if (shaders.Length > 0)
            data["files"] = Objects(data, "files").Concat(shaders).ToArray();
        if (data.ContainsKey("authMenu"))
        {
            var file = Map(data, "authMenu");
            string name = S(file, "file");
            var bytes = Convert.FromBase64String(S(file, "content"));
            using (var sha = SHA1.Create())
            {
                string digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                if (!Regex.IsMatch(name, @"\Acreate-industrial-auth-menu-[0-9]+\.[0-9]+\.[0-9]+\.jar\z") ||
                    !names.Add(name) || bytes.Length == 0 || bytes.Length > 128 * 1024 || digest != S(file, "sha1"))
                    throw new IOException("El menú de acceso de la actualización no es válido.");
            }
            data["files"] = Objects(data, "files").Concat(new[] { new Json {
                { "file", name }, { "name", "Menú de acceso" }, { "sha1", S(file, "sha1") }, { "embeddedBytes", bytes }
            } }).ToArray();
        }
        if (data.ContainsKey("bundledMod"))
        {
            var file = Map(data, "bundledMod");
            string name = S(file, "file");
            var bytes = Convert.FromBase64String(S(file, "content"));
            using (var sha = SHA1.Create())
            {
                string digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                if (!Regex.IsMatch(name, @"\A[a-zA-Z0-9][a-zA-Z0-9._+-]*\.jar\z") ||
                    !names.Add(name) || bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024 || digest != S(file, "sha1"))
                    throw new IOException("El mod incluido en el catálogo no es válido.");
            }
            data["files"] = Objects(data, "files").Concat(new[] { new Json {
                { "file", name }, { "name", S(file, "name") }, { "sha1", S(file, "sha1") }, { "embeddedBytes", bytes }
            } }).ToArray();
        }
        if (!names.Any(name => name.EndsWith(".jar", StringComparison.Ordinal)) || Map(data, "config").Count == 0)
            throw new IOException("La actualización está incompleta.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Map(data, "config"))
        {
            if (!Regex.IsMatch(entry.Key, @"\A(?:options\.txt|(?:config|defaultconfigs|kubejs)/[^\\:\x00-\x1f]+)\z") ||
                entry.Key.Split('/').Any(part => part == "" || part == "." || part == "..") || !paths.Add(entry.Key))
                throw new IOException("Hay una ruta de configuración no válida.");
            if (!(entry.Value is string)) throw new IOException("Falta el contenido de una configuración.");
            Convert.FromBase64String((string)entry.Value);
        }
        if (textures.Length > 0)
        {
            var config = Map(data, "config");
            string options = Utf8.GetString(Convert.FromBase64String(S(config, "options.txt")));
            string selection = "resourcePacks:" + Parser.Serialize(
                new[] { "vanilla", "mod_resources" }.Concat(textures.Select(file => "file/" + S(file, "file"))).ToArray());
            var selectedPacks = new Regex(@"(?m)^resourcePacks:[^\r\n]*");
            if (selectedPacks.Matches(options).Count > 1)
                throw new IOException("Hay varias selecciones de texturas en las opciones del pack.");
            string configured = selectedPacks.IsMatch(options)
                ? selectedPacks.Replace(options, match => selection)
                : options.TrimEnd('\r', '\n') + "\n" + selection + "\n";
            config["options.txt"] = Convert.ToBase64String(Utf8.GetBytes(configured));
        }
        return new PackUpdate { Data = data, Revision = revision, Version = S(data, "version"), Envelope = envelope };
    }

    static string FetchUpdate()
    {
        var request = WebRequest.CreateHttp(UpdateUrl);
        request.UserAgent = "CreateIndustrial-Launcher/2.2";
        request.AllowAutoRedirect = false;
        request.Timeout = 15000;
        request.ReadWriteTimeout = 15000;
        request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var source = response.GetResponseStream())
        using (var copy = new MemoryStream())
        {
            if (response.StatusCode != HttpStatusCode.OK) throw new IOException("GitHub no devolvió el catálogo.");
            byte[] buffer = new byte[16384];
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (copy.Length + count > MaxUpdateBytes) throw new IOException("La respuesta del canal es demasiado grande.");
                copy.Write(buffer, 0, count);
            }
            return Utf8.GetString(copy.ToArray());
        }
    }

    static PackUpdate FetchLatestUpdate(Action<string> report)
    {
        if (checkedForUpdates) return remoteRelease;
        checkedForUpdates = true;
        try { remoteRelease = ReadUpdate(FetchUpdate()); }
        catch (WebException) { report("Canal de actualizaciones temporalmente inaccesible."); }
        catch (IOException) { report("No se pudo verificar la actualización remota."); }
        catch (ArgumentException) { report("El canal de actualizaciones no devolvió un catálogo válido."); }
        catch (InvalidOperationException) { report("El canal de actualizaciones no devolvió un catálogo válido."); }
        catch (FormatException) { report("El canal de actualizaciones no devolvió un catálogo válido."); }
        catch (CryptographicException) { report("La firma del catálogo no se pudo verificar."); }
        return remoteRelease;
    }

    static void WriteUpdateFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.WriteAllBytes(part, bytes);
            if (File.Exists(path)) File.Replace(part, path, null);
            else File.Move(part, path);
        }
        finally { Cleanup(part); }
    }

    static void ApplyPackUpdate(string profile, string stage, PackUpdate previous, PackUpdate next, string active)
    {
        var nextFiles = Objects(next.Data, "files").ToList();
        var currentFiles = Objects(previous.Data, "files").ToList();
        var managedNames = new HashSet<string>(currentFiles.Concat(nextFiles).Select(item => S(item, "file")), StringComparer.OrdinalIgnoreCase);
        string mods = Path.Combine(profile, "mods");
        if (Directory.Exists(mods) && Directory.GetFiles(mods, "*.jar").Any(path => !managedNames.Contains(Path.GetFileName(path))))
            throw new IOException("Hay mods añadidos manualmente al perfil. Retíralos antes de actualizar.");
        foreach (var file in nextFiles)
        {
            string target = ComponentPath(profile, file), digest = S(file, "sha1");
            if (!ValidFile(target, digest, true) && !CopyVerified(ComponentPath(stage, file), target, digest))
                throw new IOException("Falta un archivo preparado para la actualización.");
        }
        var kept = new HashSet<string>(nextFiles.Select(item => S(item, "file")), StringComparer.OrdinalIgnoreCase);
        foreach (var file in currentFiles.Where(item => !kept.Contains(S(item, "file"))))
        {
            string path = ComponentPath(profile, file);
            if (File.Exists(path)) File.Delete(path);
        }
        var oldConfig = Map(previous.Data, "config");
        var newConfig = Map(next.Data, "config");
        foreach (var item in newConfig)
        {
            string target = SafePath(profile, item.Key);
            if (S(oldConfig, item.Key) == (string)item.Value && File.Exists(target)) continue;
            if (item.Key == "config/iris.properties" && File.Exists(target)) continue;
            if (item.Key == "options.txt" && File.Exists(target))
            {
                string before = S(oldConfig, item.Key);
                string updated = MergeOptions(File.ReadAllText(target, Utf8),
                    Utf8.GetString(Convert.FromBase64String(before)),
                    Utf8.GetString(Convert.FromBase64String((string)item.Value)),
                    Objects(next.Data, "texturePacks").Any() ? managedNames : null);
                WriteUpdateFile(target, Utf8.GetBytes(updated));
                continue;
            }
            WriteUpdateFile(target, Convert.FromBase64String((string)item.Value));
        }
        foreach (var item in oldConfig.Where(entry => !newConfig.ContainsKey(entry.Key) && entry.Key != "options.txt"))
        {
            string path = SafePath(profile, item.Key);
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(Convert.FromBase64String((string)item.Value)))
                File.Delete(path);
        }
        CheckComponents(profile);
        WriteUpdateFile(active, Utf8.GetBytes(next.Envelope));
    }

    static string MergeOptions(string current, string before, string after, HashSet<string> managedNames = null)
    {
        Func<string, string[]> lines = value => value.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Func<string, string> key = line => line.Split(new[] { ':' }, 2)[0];
        var oldDefaults = lines(before).ToDictionary(key);
        var result = lines(current).ToList();
        foreach (string option in lines(after))
        {
            string name = key(option);
            string oldOption;
            oldDefaults.TryGetValue(name, out oldOption);
            if (option == oldOption) continue;
            int index = result.FindIndex(line => key(line) == name);
            if (name == "resourcePacks" && index >= 0 && managedNames != null)
            {
                string[] selected;
                try { selected = Parser.Deserialize<string[]>(result[index].Substring(name.Length + 1)); }
                catch (ArgumentException) { selected = null; }
                catch (InvalidOperationException) { selected = null; }
                var desired = Parser.Deserialize<string[]>(option.Substring(name.Length + 1));
                var extras = (selected ?? new string[0]).Where(pack => pack != null &&
                    (!pack.StartsWith("file/", StringComparison.Ordinal) || !managedNames.Contains(pack.Substring(5))));
                result[index] = name + ":" + Parser.Serialize(desired.Concat(extras).Distinct().ToArray());
                continue;
            }
            if (index == -1) result.Add(option);
            else if (oldOption == null || result[index] == oldOption) result[index] = option;
        }
        return string.Join("\n", result) + "\n";
    }

    internal static string InstalledPackVersion()
    {
        string active = Path.Combine(StandaloneProfile, ".actualizaciones", "activa.json");
        try
        {
            using (var source = File.Exists(active) ? File.OpenRead(active) :
                System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("actualizacion-installer.json"))
            using (var reader = new StreamReader(source, Utf8))
                return ReadUpdate(reader.ReadToEnd()).Version;
        }
        catch (Exception) { return ""; }
    }

    static void PreparePackUpdates(string profile, string cachedProfile, string downloads, Action<string> report, bool allowNetwork)
    {
        string directory = Path.Combine(profile, ".actualizaciones");
        string active = Path.Combine(directory, "activa.json");
        string pending = Path.Combine(directory, "pendiente.json");
        string initial;
        using (var reader = new StreamReader(
            System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("actualizacion-base.json"), Utf8))
            initial = reader.ReadToEnd();
        var previous = ReadUpdate(File.Exists(active) ? File.ReadAllText(active, Utf8) : initial);
        Catalog = previous.Data;
        if (!File.Exists(active)) InstallConfig(profile);

        PackUpdate next = null;
        if (File.Exists(pending))
        {
            next = ReadUpdate(File.ReadAllText(pending, Utf8));
            if (next.Revision <= previous.Revision)
            {
                File.Delete(pending);
                next = null;
            }
        }
        if (next == null && allowNetwork)
        {
            report("Buscando actualizaciones del modpack.");
            next = FetchLatestUpdate(report);
        }
        if (next == null || next.Revision <= previous.Revision)
        {
            using (var bundled = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("actualizacion-installer.json"))
            {
                if (bundled != null)
                {
                    using (var reader = new StreamReader(bundled, Utf8))
                        next = ReadUpdate(reader.ReadToEnd());
                }
            }
        }
        if (next == null || next.Revision <= previous.Revision) return;
        report("Preparando Create Industrial " + next.Version + ".");
        string stage = Path.Combine(directory, "descarga-" + next.Revision);
        Directory.CreateDirectory(Path.Combine(stage, "mods"));
        Catalog = next.Data;
        try
        {
            InstallMods(stage, cachedProfile, downloads, report, allowNetwork, profile);
            WriteUpdateFile(pending, Utf8.GetBytes(next.Envelope));
            ApplyPackUpdate(profile, stage, previous, next, active);
            File.Delete(pending);
        }
        catch { Catalog = previous.Data; throw; }
        foreach (var file in Objects(next.Data, "files")) Cleanup(ComponentPath(stage, file));
    }
}
