import { createHash, createPublicKey, randomBytes, randomUUID, verify } from 'node:crypto';
import { constants, createReadStream, createWriteStream } from 'node:fs';
import { access, copyFile, mkdir, mkdtemp, readFile, readdir, rename, rm, stat, writeFile } from 'node:fs/promises';
import { execFileSync, spawn } from 'node:child_process';
import { homedir } from 'node:os';
import { basename, delimiter, dirname, join, resolve, sep } from 'node:path';
import { createServer } from 'node:http';
import { gunzipSync } from 'node:zlib';
import { Readable } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { fileURLToPath, pathToFileURL } from 'node:url';

const payload = process.env.CREATE_INDUSTRIAL_PAYLOAD || dirname(fileURLToPath(import.meta.url));
let remoteRelease = null;
const data = join(homedir(), 'Library', 'Application Support', 'CreateIndustrialLauncher');
const game = join(data, 'Perfil-0.4.0');
const engine = join(data, 'Motor');
const libraries = join(engine, 'libraries');
const assets = join(engine, 'assets');
const minecraft = '1.21.1';
const neoforge = 'neoforge-21.1.265';
const javaArch = process.arch === 'arm64' ? 'aarch64' : 'x64';
const javaBundle = join(engine, 'java-21-' + javaArch);
const java = join(javaBundle, 'Contents', 'Home', 'bin', 'java');
const installerUrl = 'https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.265/neoforge-21.1.265-installer.jar';
const manifestUrl = 'https://piston-meta.mojang.com/mc/game/version_manifest_v2.json';
const updateUrl = 'https://raw.githubusercontent.com/raspachupingames-stack/create-industrial-launcher/main/updates/actualizacion.json';
const maxUpdateBytes = 2 * 1024 * 1024;
const sha1 = /^[0-9a-f]{40}$/i;
const sha256 = /^[0-9a-f]{64}$/i;
let statusSink = console.log;
const log = (text) => statusSink(text);

async function exists(path) {
  try { await access(path); return true; }
  catch (error) { if (error.code === 'ENOENT') return false; throw error; }
}

async function json(path) {
  return JSON.parse(await readFile(path, 'utf8'));
}

function inside(root, relative) {
  const path = resolve(root, relative);
  if (!path.startsWith(root + sep)) throw new Error('Ruta de archivo fuera del perfil.');
  return path;
}

function safeUrl(value) {
  const url = new URL(value);
  if (url.protocol !== 'https:' || url.username || url.password || url.port) {
    throw new Error('La dirección de descarga no es válida.');
  }
  return url;
}

function directHost(url) {
  return ['cdn.modrinth.com', 'edge.forgecdn.net', 'mediafilez.forgecdn.net', 'media.forgecdn.net'].includes(url.hostname);
}

function directComponentUrl(file) {
  try { return typeof file.directUrl === 'string' && directHost(safeUrl(file.directUrl)) ? file.directUrl : ''; }
  catch { return ''; }
}

async function request(value, options = {}, allowRedirect = () => true) {
  const timeout = AbortSignal.timeout(240_000);
  let url = safeUrl(value);
  for (let redirects = 0; redirects <= 4; redirects++) {
    const response = await fetch(url, {
      ...options,
      headers: { 'User-Agent': 'CreateIndustrialLauncher/2.1 (macOS)', ...options.headers },
      redirect: 'manual',
      signal: options.signal ?? timeout,
    });
    if (response.ok) return response;
    const location = response.headers.get('location');
    await response.body?.cancel();
    if (response.status < 300 || response.status >= 400 || !location) {
      throw new Error(url.hostname + ' respondió HTTP ' + response.status + '.');
    }
    const destination = safeUrl(new URL(location, url));
    if (!allowRedirect(destination)) throw new Error('Redirección de descarga no autorizada.');
    url = destination;
  }
  throw new Error('Se superó el límite de redirecciones de descarga.');
}

async function getJson(url, options, allowRedirect) {
  return (await request(url, options, allowRedirect)).json();
}

async function digestFile(path, digest) {
  if (!await exists(path)) return false;
  const hash = createHash(digest.length === 64 ? 'sha256' : 'sha1');
  for await (const chunk of createReadStream(path)) hash.update(chunk);
  return hash.digest('hex') === digest.toLowerCase();
}

async function download(url, path, digest, options, allowRedirect) {
  if (!sha1.test(digest) && !sha256.test(digest)) throw new Error('Falta la suma de verificación de ' + basename(path) + '.');
  if (await digestFile(path, digest)) return;
  await mkdir(dirname(path), { recursive: true });
  const partial = path + '.' + randomUUID() + '.part';
  try {
    const response = await request(url, options, allowRedirect);
    await pipeline(Readable.fromWeb(response.body), createWriteStream(partial, { flags: 'wx' }));
    if (!await digestFile(partial, digest)) throw new Error('No coincide la suma de verificación de ' + basename(path) + '.');
    await rename(partial, path);
  } finally {
    await rm(partial, { force: true });
  }
}

async function run(program, args, cwd, output) {
  const child = spawn(program, args, { cwd, stdio: output ? ['ignore', 'pipe', 'pipe'] : 'inherit' });
  let stream;
  if (output) {
    stream = createWriteStream(output, { flags: 'w' });
    child.stdout.pipe(stream, { end: false });
    child.stderr.pipe(stream, { end: false });
  }
  try {
    return await new Promise((done, reject) => {
      child.on('error', reject);
      child.on('close', (status, signal) => signal ? reject(new Error('Proceso interrumpido por ' + signal + '.')) : done(status));
      stream?.on('error', (error) => { child.kill(); reject(error); });
    });
  } finally {
    if (stream && !stream.destroyed) await new Promise((done) => stream.end(done));
  }
}

function componentPath(profile, file) {
  if (file.folder === 'shaderpacks') return inside(join(profile, 'shaderpacks'), file.file);
  return inside(join(profile, file.file.endsWith('.zip') ? 'resourcepacks' : 'mods'), file.file);
}

function pinFiles(catalog, manifest) {
  const pins = new Map(manifest.files.map((file) => [file.fileID, file.projectID]));
  if (pins.size !== catalog.files.length || manifest.version !== '0.4.0') throw new Error('Los catálogos del modpack no coinciden.');
  return catalog.files.map((file) => {
    const page = safeUrl(file.page);
    const id = Number(page.pathname.split('/').at(-1));
    if (page.hostname !== 'www.curseforge.com' || !pins.has(id) ||
        !sha1.test(file.sha1) || basename(file.file) !== file.file) throw new Error('Entrada inválida en el catálogo del modpack.');
    const project = pins.get(id);
    pins.delete(id);
    return { ...file, id, project };
  });
}

async function importLocal(file, destination, folders) {
  for (const directory of folders) {
    const source = inside(directory, file.file);
    if (!await digestFile(source, file.sha1)) continue;
    const part = destination + '.' + randomUUID() + '.part';
    try {
      await mkdir(dirname(destination), { recursive: true });
      await copyFile(source, part, constants.COPYFILE_EXCL);
      if (!await digestFile(part, file.sha1)) continue;
      await rename(part, destination);
      return true;
    } finally { await rm(part, { force: true }); }
  }
  return false;
}

async function installMods(profile, files, extraFolder, reuseInstalled = false) {
  const folders = [...new Set([
    ...(extraFolder ? [extraFolder, join(extraFolder, 'mods'), join(extraFolder, 'resourcepacks')] : []),
    join(homedir(), 'Downloads'),
  ])];
  const needed = [];
  for (const file of files) {
    const destination = componentPath(profile, file);
    const sources = reuseInstalled ? [dirname(componentPath(game, file)), ...folders] : folders;
    if (await digestFile(destination, file.sha1)) continue;
    if (Buffer.isBuffer(file.embeddedBytes)) {
      await writeAtomic(destination, file.embeddedBytes);
      continue;
    }
    if (await importLocal(file, destination, sources)) continue;
    needed.push(file);
  }
  const missing = [];
  for (const file of needed) {
    const destination = componentPath(profile, file);
    const url = directComponentUrl(file);
    if (url) {
      try {
        log('Descargando ' + file.name + '.');
        await download(url, destination, file.sha1, {}, directHost);
      } catch (error) {
        log(file.name + ' - ' + error.message);
      }
    }
    if (!await digestFile(destination, file.sha1)) missing.push(file);
  }
  if (missing.length) {
    log('\nDescarga estos archivos y déjalos en Descargas:');
    for (const file of missing) {
      log('  ' + file.file + '\n  ' + file.page);
    }
    throw new Error('Faltan ' + missing.length + ' archivos. Vuelve a abrir Create Industrial tras descargarlos.');
  }
  const expected = new Set(files.map((file) => file.file));
  const extra = (await readdir(join(profile, 'mods'))).find((file) => file.endsWith('.jar') && !expected.has(file));
  if (extra) throw new Error('Hay un mod adicional en el perfil: ' + extra + '. Retíralo para usar el mismo pack que el servidor.');
}

async function parseUpdate(envelope) {
  if (Buffer.byteLength(envelope) > maxUpdateBytes) throw new Error('El catálogo de actualizaciones es demasiado grande.');
  const wrapper = JSON.parse(envelope);
  const bytes = Buffer.from(wrapper.payload, 'base64');
  const publicKey = await json(join(payload, 'firma-publica.json'));
  const key = createPublicKey({ format: 'jwk', key: {
    kty: 'RSA', n: Buffer.from(publicKey.modulus, 'base64').toString('base64url'),
    e: Buffer.from(publicKey.exponent, 'base64').toString('base64url'),
  } });
  if (!verify('sha256', bytes, key, Buffer.from(wrapper.signature, 'base64'))) throw new Error('La firma de la actualización no es válida.');
  if (wrapper.encoding !== undefined && wrapper.encoding !== 'gzip') {
    throw new Error('La codificación de la actualización no es válida.');
  }
  const decoded = wrapper.encoding === 'gzip' ? gunzipSync(bytes, { maxOutputLength: 8 * 1024 * 1024 }) : bytes;
  const update = JSON.parse(decoded.toString('utf8'));
  if (update.protocol !== 1 || !Number.isSafeInteger(update.revision) || update.revision < 1 ||
      update.minecraft !== minecraft || update.loader !== neoforge || !/^\d+\.\d+\.\d+$/.test(update.version)) {
    throw new Error('La actualización requiere una versión distinta del launcher.');
  }
  const pins = new Set();
  const names = new Set();
  for (const file of update.files) {
    const url = safeUrl(file.page);
    if (!Number.isSafeInteger(file.id) || file.id < 1 || !Number.isSafeInteger(file.project) || file.project < 1 ||
        url.hostname !== 'www.curseforge.com' || url.pathname.split('/').at(-1) !== String(file.id) ||
        !/^[^\\/:\x00-\x1f]+\.(jar|zip)$/.test(file.file) || !sha1.test(file.sha1) ||
        pins.has(file.id) || names.has(file.file.toLowerCase())) throw new Error('El catálogo de mods no es válido.');
    pins.add(file.id);
    names.add(file.file.toLowerCase());
  }
  const textures = update.texturePacks ?? [];
  if (!Array.isArray(textures)) throw new Error('El catálogo de texturas no es válido.');
  for (const file of textures) {
    if (!/^[^\\/:\x00-\x1f]+\.zip$/.test(file.file) ||
        !/^https:\/\/modrinth\.com\/resourcepack\/[a-z0-9-]+\/version\/[A-Za-z0-9]+$/.test(file.page) ||
        !directComponentUrl(file).startsWith('https://cdn.modrinth.com/') || !sha1.test(file.sha1) || names.has(file.file.toLowerCase())) {
      throw new Error('El catálogo de texturas de la actualización no es válido.');
    }
    names.add(file.file.toLowerCase());
    update.files.push(file);
  }
  const shaders = update.shaderPacks ?? [];
  if (!Array.isArray(shaders)) throw new Error('El catálogo de shaders no es válido.');
  for (const file of shaders) {
    if (!/^[^\\/:\x00-\x1f]+\.zip$/.test(file.file) ||
        !/^https:\/\/modrinth\.com\/shader\/[a-z0-9-]+\/version\/[A-Za-z0-9]+$/.test(file.page) ||
        !directComponentUrl(file).startsWith('https://cdn.modrinth.com/') || !sha1.test(file.sha1) || names.has(file.file.toLowerCase())) {
      throw new Error('El catálogo de shaders de la actualización no es válido.');
    }
    names.add(file.file.toLowerCase());
    update.files.push({ ...file, folder: 'shaderpacks' });
  }
  if (Object.hasOwn(update, 'authMenu')) {
    const { file, sha1: digest, content } = update.authMenu;
    const bytes = Buffer.from(content, 'base64');
    if (!/^create-industrial-auth-menu-\d+\.\d+\.\d+\.jar$/.test(file) ||
        names.has(file.toLowerCase()) || !bytes.length || bytes.length > 128 * 1024 ||
        createHash('sha1').update(bytes).digest('hex') !== digest) {
      throw new Error('El menú de acceso de la actualización no es válido.');
    }
    names.add(file.toLowerCase());
    update.files.push({ file, name: 'Menú de acceso', sha1: digest, embeddedBytes: bytes });
  }
  if (Object.hasOwn(update, 'bundledMod')) {
    const { file, name, sha1: digest, content } = update.bundledMod;
    const bytes = Buffer.from(content, 'base64');
    if (!/^[a-zA-Z0-9][a-zA-Z0-9._+-]*\.jar$/.test(file) ||
        names.has(file.toLowerCase()) || !bytes.length || bytes.length > 2 * 1024 * 1024 ||
        createHash('sha1').update(bytes).digest('hex') !== digest) {
      throw new Error('El mod incluido en el catálogo no es válido.');
    }
    names.add(file.toLowerCase());
    update.files.push({ file, name, sha1: digest, embeddedBytes: bytes });
  }
  if (![...names].some((name) => name.endsWith('.jar')) || !Object.keys(update.config).length) throw new Error('La actualización está incompleta.');
  const paths = new Set();
  for (const [path, contents] of Object.entries(update.config)) {
    if (!/^(?:options\.txt|(?:config|defaultconfigs|kubejs)\/[^\\:\x00-\x1f]+)$/.test(path) ||
        path.split('/').some((part) => ['', '.', '..'].includes(part)) ||
        paths.has(path.toLowerCase()) || typeof contents !== 'string') throw new Error('Hay una ruta de configuración no válida.');
    paths.add(path.toLowerCase());
  }
  if (textures.length) {
    const options = Buffer.from(update.config['options.txt'] ?? '', 'base64').toString('utf8');
    const selection = JSON.stringify(['vanilla', 'mod_resources', ...textures.map((file) => 'file/' + file.file)]);
    const selectedPacks = /^resourcePacks:[^\r\n]*/gm;
    const existing = [...options.matchAll(selectedPacks)].length;
    if (existing > 1) {
      throw new Error('Hay varias selecciones de texturas en las opciones del pack.');
    }
    const line = 'resourcePacks:' + selection;
    const configured = existing ? options.replace(selectedPacks, () => line) : options.replace(/[\r\n]+$/, '') + '\n' + line + '\n';
    update.config['options.txt'] = Buffer.from(configured).toString('base64');
  }
  return { ...update, envelope };
}

async function writeAtomic(path, content) {
  const part = path + '.' + randomUUID() + '.part';
  await mkdir(dirname(path), { recursive: true });
  try {
    await writeFile(part, content, { flag: 'wx' });
    await rename(part, path);
  } finally { await rm(part, { force: true }); }
}

async function remoteUpdate() {
  log('Buscando actualizaciones de Create Industrial…');
  try {
    const response = await request(updateUrl, { signal: AbortSignal.timeout(15000), cache: 'no-store' }, () => false);
    const buffers = [];
    let size = 0;
    for await (const chunk of Readable.fromWeb(response.body)) {
      size += chunk.length;
      if (size > maxUpdateBytes) throw new Error('La respuesta del canal es demasiado grande.');
      buffers.push(chunk);
    }
    return await parseUpdate(Buffer.concat(buffers).toString('utf8'));
  } catch (error) {
    log('Canal de actualizaciones inaccesible o inválido. Se usará la última versión instalada.');
    return null;
  }
}

function mergeOptions(current, before, after, managedNames = null) {
  const options = (value) => value.split(/\r?\n/).filter(Boolean).map((line) => [line.split(':', 1)[0], line]);
  const oldDefaults = new Map(options(before));
  const result = new Map(options(current));
  for (const [key, line] of options(after)) {
    const previous = oldDefaults.get(key);
    if (line === previous) continue;
    if (key === 'resourcePacks' && result.has(key) && managedNames) {
      let selected;
      try { selected = JSON.parse(result.get(key).slice(key.length + 1)); }
      catch { selected = []; }
      const desired = JSON.parse(line.slice(key.length + 1));
      const extras = (Array.isArray(selected) ? selected : []).filter((pack) => typeof pack === 'string' &&
        (!pack.startsWith('file/') || !managedNames.has(pack.slice(5).toLowerCase())));
      result.set(key, key + ':' + JSON.stringify([...new Set([...desired, ...extras])]));
      continue;
    }
    if (!result.has(key) || previous === undefined || result.get(key) === previous) result.set(key, line);
  }
  return [...result.values()].join('\n') + '\n';
}

async function prepareUpdates(extraFolder, published = remoteRelease) {
  const directory = join(game, '.actualizaciones');
  const activePath = join(directory, 'activa.json');
  const pendingPath = join(directory, 'pendiente.json');
  const hasActive = await exists(activePath);
  const previous = await parseUpdate(await readFile(hasActive ? activePath : join(payload, 'actualizacion-base.json'), 'utf8'));
  if (!hasActive) {
    for (const [path, content] of Object.entries(previous.config)) {
      const target = inside(game, path);
      if (!await exists(target)) await writeAtomic(target, Buffer.from(content, 'base64'));
    }
  }

  let next = await exists(pendingPath) ? await parseUpdate(await readFile(pendingPath, 'utf8')) : null;
  if (next && next.revision <= previous.revision) {
    await rm(pendingPath, { force: true });
    next = null;
  }
  next ??= published;
  if (!next || next.revision <= previous.revision) {
    const bundled = join(payload, 'actualizacion-installer.json');
    if (await exists(bundled)) next = await parseUpdate(await readFile(bundled, 'utf8'));
  }
  if (!next || next.revision <= previous.revision) return previous;

  log('Preparando el modpack ' + next.version + '…');
  const stage = join(directory, 'descarga-' + next.revision);
  await mkdir(join(stage, 'mods'), { recursive: true });
  await mkdir(join(stage, 'resourcepacks'), { recursive: true });
  await installMods(stage, next.files, extraFolder, true);
  const expected = new Set([...next.files, ...previous.files].map((file) => file.file.toLowerCase()));
  const extra = (await readdir(join(game, 'mods'))).find((name) => name.endsWith('.jar') && !expected.has(name.toLowerCase()));
  if (extra) throw new Error('Retira el mod añadido manualmente antes de actualizar: ' + extra);
  await writeAtomic(pendingPath, next.envelope);

  for (const file of next.files) {
    const target = componentPath(game, file);
    if (!await digestFile(target, file.sha1) &&
        !await importLocal(file, target, [dirname(componentPath(stage, file))])) {
      throw new Error('Falta un archivo preparado para actualizar: ' + file.file);
    }
  }
  const retained = new Set(next.files.map((file) => file.file.toLowerCase()));
  for (const file of previous.files) {
    if (!retained.has(file.file.toLowerCase())) await rm(componentPath(game, file), { force: true });
  }
  for (const [path, content] of Object.entries(next.config)) {
    const target = inside(game, path);
    if (await exists(target)) {
      if (previous.config[path] === content) continue;
      if (path === 'config/iris.properties') continue;
      if (path === 'options.txt') {
        const merged = mergeOptions(await readFile(target, 'utf8'),
          Buffer.from(previous.config[path] ?? '', 'base64').toString('utf8'),
          Buffer.from(content, 'base64').toString('utf8'), next.texturePacks?.length ? expected : null);
        await writeAtomic(target, merged);
        continue;
      }
    }
    await writeAtomic(target, Buffer.from(content, 'base64'));
  }
  for (const [path, content] of Object.entries(previous.config)) {
    if (path === 'options.txt' || Object.hasOwn(next.config, path)) continue;
    const target = inside(game, path);
    if (await exists(target) && (await readFile(target)).equals(Buffer.from(content, 'base64'))) await rm(target);
  }
  await writeAtomic(activePath, next.envelope);
  await rm(pendingPath, { force: true });
  for (const file of next.files) await rm(componentPath(stage, file), { force: true });
  return next;
}

async function ensureJava() {
  if (await exists(java)) return;
  log('Descargando Java 21 para ' + (process.arch === 'arm64' ? 'Apple Silicon' : 'Intel') + '…');
  const builds = await getJson('https://api.adoptium.net/v3/assets/latest/21/hotspot?architecture=' +
    javaArch + '&image_type=jre&os=mac&vendor=eclipse');
  const archive = builds[0]?.binary?.package;
  if (!archive?.link || !sha256.test(archive.checksum)) throw new Error('Adoptium no devolvió una descarga verificable de Java 21.');
  const staging = await mkdtemp(join(engine, 'java-instalacion-'));
  try {
    const tarball = join(staging, 'java.tar.gz');
    await download(archive.link, tarball, archive.checksum);
    if (await run('/usr/bin/tar', ['-xzf', tarball, '-C', staging], engine) !== 0) {
      throw new Error('No se pudo extraer Java 21.');
    }
    for (const entry of await readdir(staging, { withFileTypes: true })) {
      if (!entry.isDirectory()) continue;
      const home = join(staging, entry.name, 'Contents', 'Home');
      if (!await exists(join(home, 'bin', 'java'))) continue;
      if (await run(join(home, 'bin', 'java'), ['-version'], engine) !== 0) break;
      await rename(join(staging, entry.name), javaBundle);
      return;
    }
    throw new Error('No se encontró un Java 21 compatible en la descarga.');
  } finally { await rm(staging, { recursive: true, force: true }); }
}

function allowed(item, arch, osVersion) {
  if (!item.rules) return true;
  let included = false;
  const archAliases = arch === 'arm64' ? ['arm64', 'aarch64'] : ['x64', 'x86_64', 'amd64'];
  for (const { action, os = {}, features = {} } of item.rules) {
    if ((os.name && os.name !== 'osx') || (os.arch && !archAliases.includes(os.arch)) ||
        (os.version && !new RegExp(os.version).test(osVersion)) || Object.values(features).some(Boolean)) continue;
    included = action === 'allow';
  }
  return included;
}

function librarySet(versions, arch, osVersion) {
  const native = arch === 'arm64' ? 'natives-macos-arm64' : 'natives-macos';
  const selected = new Map();
  for (const lib of versions.flatMap((version) => version.libraries)) {
    if (!allowed(lib, arch, osVersion)) continue;
    const [group, name, , classifier = ''] = lib.name.split(':');
    if (classifier.startsWith('natives-') && classifier !== native && classifier !== 'natives-macos-patch') continue;
    const id = [group, name, classifier].join(':');
    if (!selected.has(id)) selected.set(id, lib.downloads?.artifact);
  }
  return [...selected.values()];
}

async function parallel(items, job) {
  let index = 0;
  let failure;
  await Promise.all(Array.from({ length: Math.min(8, items.length) }, async () => {
    while (!failure && index < items.length) {
      try { await job(items[index++]); }
      catch (error) { failure ??= error; }
    }
  }));
  if (failure) throw failure;
}

function versionFile(version, suffix = '.json') {
  return join(engine, 'versions', version, version + suffix);
}

async function ensureMinecraft(osVersion) {
  const path = versionFile(minecraft);
  if (await exists(join(engine, 'minecraft-mac-' + process.arch + '.ok')) && await exists(path)) return json(path);
  log('Preparando Minecraft 1.21.1 y sus bibliotecas…');
  const manifest = await getJson(manifestUrl);
  const pinned = manifest.versions.find((version) => version.id === minecraft);
  if (!pinned) throw new Error('El catálogo oficial no devolvió Minecraft 1.21.1.');
  await download(pinned.url, path, pinned.sha1);
  const vanilla = await json(path);
  await download(vanilla.downloads.client.url, versionFile(minecraft, '.jar'), vanilla.downloads.client.sha1);
  await parallel(librarySet([vanilla], process.arch, osVersion), (item) =>
    download(item.url, inside(libraries, item.path), item.sha1));
  const index = vanilla.assetIndex;
  const indexPath = inside(join(assets, 'indexes'), index.id + '.json');
  await download(index.url, indexPath, index.sha1);
  const hashes = [...new Set(Object.values((await json(indexPath)).objects).map((object) => object.hash))];
  let completed = 0;
  await parallel(hashes, async (hash) => {
    if (!sha1.test(hash)) throw new Error('El catálogo de recursos contiene un identificador incorrecto.');
    const part = hash.slice(0, 2) + '/' + hash;
    await download('https://resources.download.minecraft.net/' + part, inside(join(assets, 'objects'), part), hash);
    if (++completed % 200 === 0 || completed === hashes.length) log('Recursos de Minecraft ' + completed + '/' + hashes.length);
  });
  const logger = vanilla.logging?.client?.file;
  if (logger) await download(logger.url, inside(join(assets, 'log_configs'), logger.id), logger.sha1);
  await writeFile(join(engine, 'minecraft-mac-' + process.arch + '.ok'), '');
  return vanilla;
}

async function ensureNeoForge() {
  const installed = versionFile(neoforge);
  if (await exists(join(engine, neoforge + '.ok')) && await exists(installed)) return json(installed);
  log('Instalando NeoForge 21.1.265…');
  const file = join(engine, neoforge + '-installer.jar');
  const checksum = (await (await request(installerUrl + '.sha256')).text()).trim().split(/\s/)[0];
  await download(installerUrl, file, checksum);
  const profiles = join(engine, 'launcher_profiles.json');
  if (!await exists(profiles)) await writeFile(profiles, '{"profiles":{}}');
  const installLog = join(engine, 'instalacion-neoforge.log');
  if (await run(java, ['-jar', file, '--installClient', engine], engine, installLog) !== 0 || !await exists(installed)) {
    throw new Error('La instalación de NeoForge se interrumpió. Revisa ' + installLog + '.');
  }
  const loader = await json(installed);
  if (loader.inheritsFrom !== minecraft || loader.mainClass !== 'cpw.mods.bootstraplauncher.BootstrapLauncher') {
    throw new Error('La versión instalada de NeoForge no coincide con el modpack.');
  }
  await writeFile(join(engine, neoforge + '.ok'), '');
  return loader;
}

function localId(name) {
  const bytes = createHash('md5').update('OfflinePlayer:' + name).digest();
  bytes[6] = (bytes[6] & 15) | 48;
  bytes[8] = (bytes[8] & 63) | 128;
  return bytes.toString('hex');
}

function launchArgs(vanilla, loader, nickname, memory, arch, osVersion, paths) {
  const classpath = librarySet([loader, vanilla], arch, osVersion).map((item) => inside(paths.libraries, item.path));
  classpath.push(paths.client);
  const values = {
    auth_player_name: nickname, auth_uuid: localId(nickname),
    auth_access_token: '0', clientid: '', auth_xuid: '', user_type: 'legacy', version_type: 'release',
    version_name: minecraft, game_directory: paths.game, assets_root: paths.assets,
    assets_index_name: vanilla.assetIndex.id, natives_directory: paths.natives,
    classpath: classpath.join(paths.separator), classpath_separator: paths.separator,
    library_directory: paths.libraries, launcher_name: 'CreateIndustrial', launcher_version: '2.1',
  };
  function args(section) {
    return [vanilla, loader].flatMap((version) => version.arguments?.[section] ?? [])
      .flatMap((arg) => typeof arg === 'string' ? [arg] : allowed(arg, arch, osVersion) ? arg.value : [])
      .map((arg) => arg.replace(/\$\{([^}]+)\}/g, (_, key) => {
        if (!(key in values)) throw new Error('Argumento de Minecraft desconocido: ' + key);
        return values[key];
      }));
  }
  const jvm = args('jvm');
  const logger = vanilla.logging?.client;
  if (logger) jvm.push(logger.argument.replace('$' + '{path}', inside(join(paths.assets, 'log_configs'), logger.file.id)));
  return { classpath, args: ['-Xms512M', '-Xmx' + (memory * 1024) + 'M', '-Xdock:name=Create Industrial',
    ...jvm, loader.mainClass, ...args('game')] };
}

const launcherPage = '<!doctype html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Create Industrial</title><link rel="stylesheet" href="style.css"><script defer src="ui.js"></script></head><body><main><header><h1>Create Industrial</h1><p id="version">Minecraft 1.21.1 · NeoForge</p></header><section><form><div class="fields"><label>Nombre de jugador<input id="player" required pattern="[A-Za-z0-9_]{3,16}" maxlength="16" autocomplete="off" aria-describedby="player-hint"><small id="player-hint">Usa el mismo nombre al volver al servidor.</small></label><label>Memoria para Minecraft (GB)<input id="memory" required type="number" min="3" max="16" step="0.5" value="3.5" aria-describedby="ram-hint"><small id="ram-hint">3,5 GB con 8 GB de RAM total</small></label></div><button id="play" type="submit">Jugar</button></form></section><section class="session"><div class="session-head"><h2>Estado</h2><button id="logs" type="button">Ver detalles</button></div><p id="status" role="status">Listo para jugar.</p><progress hidden aria-label="Preparando Minecraft"></progress><pre hidden id="details" tabindex="0"></pre></section></main></body></html>';

const launcherStyle = [
  ':root{color-scheme:dark;--bg:#171513;--surface:#2b2723;--field:#38322c;--ink:#f8f1e8;--muted:#c0b5a9;--accent:#ffbd71}',
  '*{box-sizing:border-box}body{margin:0;min-height:100vh;background:radial-gradient(ellipse at 85% 5%,#39261b 0,transparent 45%),var(--bg);color:var(--ink);font:16px -apple-system,BlinkMacSystemFont,system-ui,sans-serif}',
  'main{width:min(688px,calc(100% - 40px));margin:clamp(32px,9vh,110px) auto 40px}header{border-left:4px solid var(--accent);padding-left:20px;margin-bottom:28px}',
  'h1{font-size:clamp(2.5rem,7vw,4rem);letter-spacing:-.05em;line-height:1;margin:0 0 14px}header p{margin:0;color:var(--accent)}',
  'section{background:var(--surface);border:1px solid #474038;border-radius:12px;padding:24px;margin-top:16px}.fields{display:grid;grid-template-columns:3fr 2fr;gap:18px}',
  'label{display:flex;flex-direction:column;gap:8px;font-weight:650}small,#status{color:var(--muted);font-size:.88rem;font-weight:400}',
  'input{font:inherit;min-width:0;border-radius:6px;background:var(--field);border:1px solid #655849;color:var(--ink);padding:9px 12px}',
  'button{font:inherit;border-radius:7px;border:1px solid transparent;font-weight:700;cursor:pointer}button:disabled{opacity:.6;cursor:wait}',
  '#play{display:block;width:100%;padding:12px;margin-top:23px;background:var(--accent);color:#241a12}#play:hover:not(:disabled){background:#ffcc91}',
  '.session-head{display:flex;justify-content:space-between;gap:12px;align-items:center}h2{font-size:1rem;margin:0}#logs{padding:5px 9px;background:transparent;color:var(--accent);border-color:#655849;font-size:.8rem}',
  'progress{width:100%;height:7px;accent-color:var(--accent)}pre{overflow:auto;max-height:170px;margin-bottom:0;white-space:pre-wrap;color:var(--muted);font-size:.8rem}',
  ':focus-visible{outline:2px solid var(--accent);outline-offset:3px}[hidden]{display:none!important}@media(max-width:560px){.fields{grid-template-columns:1fr}section{padding:17px}}'
].join('');

const launcherScript = [
  'const form=document.querySelector("form"),player=document.querySelector("#player"),memory=document.querySelector("#memory");',
  'const play=document.querySelector("#play"),status=document.querySelector("#status"),version=document.querySelector("#version");',
  'const details=document.querySelector("#details"),logs=document.querySelector("#logs"),progress=document.querySelector("progress");',
  'function lock(value){play.disabled=player.disabled=memory.disabled=value;}',
  'async function refresh(initial=false){try{const reply=await fetch("status",{cache:"no-store"});if(!reply.ok)throw Error();const state=await reply.json();',
  'if(initial){player.value=state.player||"";memory.value=state.memory;}',
  'version.textContent="Minecraft 1.21.1 · NeoForge"+(state.version?" · Modpack "+state.version:"");',
  'status.textContent=state.status;details.textContent=state.details.join("\\n");progress.hidden=state.phase!=="prepare";',
  'lock(state.phase!=="idle");}catch{status.textContent="El launcher se cerró. Abre Create Industrial para volver a jugar.";lock(true);clearInterval(timer);}}',
  'form.addEventListener("submit",async(event)=>{event.preventDefault();lock(true);try{',
  'const reply=await fetch("play",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({player:player.value.trim(),memory:Number(memory.value)})});',
  'if(!reply.ok)throw Error((await reply.json()).message);await refresh();}',
  'catch(error){status.textContent=error.message;lock(false);}});',
  'logs.addEventListener("click",()=>{details.hidden=!details.hidden;logs.textContent=details.hidden?"Ver detalles":"Ocultar detalles";});',
  'const timer=setInterval(refresh,1100);void refresh(true);'
].join('\n');

async function showLauncher(saved, startingVersion, launch, openPage) {
  const state = { player: saved.player || '', memory: validMemory(saved.memory) ? saved.memory : 3.5,
    version: startingVersion, status: 'Listo para jugar.', phase: 'idle', details: [] };
  const token = randomBytes(24).toString('hex');
  const prefix = '/' + token + '/';
  let lastContact = Date.now();
  let origin;
  const report = (message) => {
    const lines = message.trim().split(/\r?\n/);
    state.status = lines.at(-1);
    state.details = [...state.details, ...lines].slice(-40);
  };
  const routes = {
    '': ['text/html; charset=utf-8', launcherPage],
    'style.css': ['text/css; charset=utf-8', launcherStyle],
    'ui.js': ['text/javascript; charset=utf-8', launcherScript]
  };

  async function handle(req, res) {
    const send = (code, mime, body) => {
      res.writeHead(code, {
        'Content-Type': mime, 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff',
        'Content-Security-Policy': "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
        'Referrer-Policy': 'no-referrer',
      });
      res.end(body);
    };
    const jsonResponse = (code, value) => send(code, 'application/json; charset=utf-8', JSON.stringify(value));
    if (req.headers.host !== new URL(origin).host || !req.url.startsWith(prefix)) return send(404, 'text/plain', '404');
    const route = req.url.slice(prefix.length);
    if (req.method === 'GET' && Object.hasOwn(routes, route)) {
      lastContact = Date.now();
      return send(200, ...routes[route]);
    }
    if (req.method === 'GET' && route === 'status') {
      lastContact = Date.now();
      return jsonResponse(200, state);
    }
    if (req.method !== 'POST' || route !== 'play' || req.headers.origin !== origin ||
        req.headers['content-type'] !== 'application/json') return send(404, 'text/plain', '404');
    if (state.phase !== 'idle') return jsonResponse(409, { message: 'Ya hay una partida en preparación.' });

    let request = '';
    for await (const chunk of req) {
      request += chunk;
      if (request.length > 512) return jsonResponse(413, { message: 'La solicitud es demasiado larga.' });
    }
    let player, memory;
    try { ({ player, memory } = JSON.parse(request)); }
    catch { return jsonResponse(400, { message: 'Revisa los campos del formulario.' }); }
    if (typeof player !== 'string' || !/^[A-Za-z0-9_]{3,16}$/.test(player) || !validMemory(memory)) {
      return jsonResponse(400, { message: 'Escribe un nombre válido y elige entre 3 y 16 GB de memoria.' });
    }
    if (state.phase !== 'idle') return jsonResponse(409, { message: 'Ya hay una partida en preparación.' });
    lastContact = Date.now();
    Object.assign(state, { player, memory, phase: 'prepare', details: [] });
    report('Comprobando el perfil.');
    jsonResponse(202, { accepted: true });
    void launch(player, memory, (version) => { state.version = version; }, () => { state.phase = 'playing'; })
      .then(() => report('Minecraft se cerró.'))
      .catch((error) => report(error.message))
      .finally(() => { state.phase = 'idle'; });
  }

  const server = createServer((req, res) => {
    void handle(req, res).catch(() => {
      if (!res.headersSent) res.writeHead(400, { 'Cache-Control': 'no-store' });
      res.end();
    });
  });
  server.requestTimeout = 10_000;
  server.headersTimeout = 10_000;
  await new Promise((done, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', done);
  });
  origin = 'http://127.0.0.1:' + server.address().port;
  const closed = new Promise((done) => server.once('close', done));
  const idle = setInterval(() => {
    if (state.phase === 'idle' && Date.now() - lastContact > 600_000) server.close();
  }, 20_000);
  const prior = statusSink;
  statusSink = report;
  try {
    await openPage(origin + prefix);
    await closed;
  } finally {
    clearInterval(idle);
    server.close();
    statusSink = prior;
  }
}

function validMemory(memory) {
  return typeof memory === 'number' && Number.isInteger(memory * 2) && memory >= 3 && memory <= 16;
}

async function main() {
  if (process.platform !== 'darwin' || !['arm64', 'x64'].includes(process.arch)) throw new Error('Usa este launcher en macOS.');
  await mkdir(engine, { recursive: true });
  remoteRelease = await remoteUpdate();
  const args = process.argv.slice(2);
  if (args.length && (args.length !== 2 || args[0] !== '--archivos')) throw new Error('Uso: Jugar.command [--archivos carpeta]');
  const extra = args[1] ? resolve(args[1]) : '';
  if (extra && !(await stat(extra)).isDirectory()) throw new Error('La ruta de los archivos debe ser una carpeta.');
  await mkdir(join(game, 'mods'), { recursive: true });
  await mkdir(join(game, 'resourcepacks'), { recursive: true });
  const settings = join(data, 'ajustes-mac.json');
  const old = await exists(settings) ? await json(settings) : {};
  const osVersion = execFileSync('/usr/bin/sw_vers', ['-productVersion'], { encoding: 'utf8' }).trim();
  const releasePath = join(game, '.actualizaciones', 'activa.json');
  const knownRelease = remoteRelease ?? await parseUpdate(await readFile(await exists(releasePath) ?
    releasePath : join(payload, 'actualizacion-installer.json'), 'utf8'));
  const launch = async (player, memory, setVersion, setPlaying) => {
    const lock = join(engine, 'jugando.lock');
    try { await writeFile(lock, String(process.pid), { flag: 'wx' }); }
    catch (error) {
      if (error.code === 'EEXIST') throw new Error('Ya hay una sesión del launcher. Si se cerró de forma inesperada, revisa Motor/jugando.lock.');
      throw error;
    }
    try {
      await writeAtomic(settings, JSON.stringify({ player, memory }));
      const catalog = await prepareUpdates(extra);
      setVersion(catalog.version);
      await installMods(game, catalog.files, extra);
      await ensureJava();
      const vanilla = await ensureMinecraft(osVersion);
      const loader = await ensureNeoForge();
      const natives = join(engine, 'natives-mac-' + process.arch);
      await mkdir(natives, { recursive: true });
      const client = versionFile(minecraft, '.jar');
      const plan = launchArgs(vanilla, loader, player, memory, process.arch, osVersion,
        { client, libraries, assets, natives, game, separator: delimiter });
      for (const file of plan.classpath) {
        if (!await exists(file)) throw new Error('Falta la biblioteca ' + basename(file) + '.');
      }
      log('Minecraft está iniciando.');
      setPlaying();
      if (await run(java, plan.args, game, join(data, 'inicio-minecraft.log')) !== 0) {
        throw new Error('Minecraft se cerró con un error. Revisa inicio-minecraft.log en la carpeta CreateIndustrialLauncher.');
      }
    } finally { await rm(lock, { force: true }); }
  };
  await showLauncher(old, knownRelease.version, launch, (url) => {
    execFileSync('/usr/bin/open', [url], { stdio: 'ignore' });
  });
}

export { allowed, librarySet, launchArgs, localId, pinFiles, parseUpdate, prepareUpdates, installMods, mergeOptions, showLauncher };

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  main().catch((error) => {
    console.error('\n' + error.message);
    process.exitCode = 1;
  });
}
