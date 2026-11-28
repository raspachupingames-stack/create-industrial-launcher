import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync, rmdirSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { crc32, deflateSync, inflateSync } from 'node:zlib';

const zipFile = resolve(process.argv[2] || 'Create_Industrial_Launcher_Mac.zip');
const destination = resolve(process.argv[3] || 'Create_Industrial_Launcher_Mac.dmg');
const bundle = 'Create Industrial.app/Contents';
const resources = bundle + '/Resources';

function tar(args) {
  const exe = process.platform === 'win32' ? 'tar.exe' : 'bsdtar';
  const result = spawnSync(exe, args, { maxBuffer: 8 * 1024 * 1024, windowsHide: true });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error(result.stderr.toString('utf8') || 'Falló la operación de tar.');
  return result.stdout;
}

function tarHeader(path, mode, size, type, target = '') {
  assert(Buffer.byteLength(path) <= 100);
  const header = Buffer.alloc(512);
  header.write(path, 0, 100);
  function octal(value, offset, width) {
    header.write(value.toString(8).padStart(width - 1, '0') + '\0', offset, width, 'ascii');
  }
  octal(mode, 100, 8);
  octal(0, 108, 8);
  octal(0, 116, 8);
  octal(size, 124, 12);
  octal(Math.floor(Date.now() / 1000), 136, 12);
  header.fill(32, 148, 156);
  header.write(type, 156);
  header.write(target, 157, 100);
  header.write('ustar\0', 257, 6);
  header.write('00', 263, 2);
  header.write(header.reduce((sum, byte) => sum + byte, 0).toString(8).padStart(6, '0') + '\0 ', 148, 8);
  return header;
}

function buildIso(scratch) {
  const folders = ['Create Industrial.app', bundle, bundle + '/MacOS', resources, resources + '/Launcher'];
  const files = [
    bundle + '/Info.plist', bundle + '/MacOS/create-industrial', resources + '/Jugar.command',
    resources + '/Launcher/launcher.mjs', resources + '/Launcher/firma-publica.json',
    resources + '/Launcher/actualizacion-base.json', resources + '/Launcher/actualizacion-installer.json', 'LEEME.md',
  ];
  const contents = new Map(files.map((path) => [path, tar(['-xOf', zipFile, path])]));
  const executable = new Set([bundle + '/MacOS/create-industrial', resources + '/Jugar.command']);
  const blocks = folders.map((path) => tarHeader(path + '/', 0o755, 0, '5'));
  blocks.push(tarHeader('Applications', 0o777, 0, '2', '/Applications'));
  for (const [path, data] of contents) {
    assert(data.length > 0);
    blocks.push(tarHeader(path, executable.has(path) ? 0o755 : 0o644, data.length, '0'), data);
    blocks.push(Buffer.alloc((512 - data.length % 512) % 512));
  }
  blocks.push(Buffer.alloc(1024));
  const tarPath = join(scratch, 'app.tar');
  const isoPath = join(scratch, 'launcher.iso');
  writeFileSync(tarPath, Buffer.concat(blocks));
  tar(['--format', 'iso9660', '--options', 'iso9660:rockridge,iso9660:!joliet,iso9660:volume-id=Create Industrial',
    '-cf', isoPath, '@' + tarPath]);

  const entries = tar(['-tvf', isoPath]).toString('utf8').split(/\r?\n/);
  for (const path of executable) assert(entries.some((line) => line.startsWith('-r-xr-xr-x') && line.endsWith(path)),
    'El archivo perdió los permisos de ejecución: ' + path);
  assert(entries.some((line) => line.startsWith('l') && line.includes('Applications -> /Applications')));
  for (const [path, data] of contents) assert(tar(['-xOf', isoPath, path]).equals(data), 'El archivo no coincide: ' + path);
  return readFileSync(isoPath);
}

function checksum(buffer, offset, value) {
  buffer.writeUInt32BE(2, offset);
  buffer.writeUInt32BE(32, offset + 4);
  buffer.writeUInt32BE(value, offset + 8);
}

function wrapImage(iso) {
  assert.equal(iso.length % 512, 0);
  assert.equal(iso.toString('ascii', 32769, 32774), 'CD001');
  const sectors = BigInt(iso.length / 512);
  const compressed = deflateSync(iso);
  // One compressed BLKX run and one terminator cover the entire optical image.
  const map = Buffer.alloc(204 + 2 * 40);
  map.write('mish', 0);
  map.writeUInt32BE(1, 4);
  map.writeBigUInt64BE(sectors, 16);
  map.writeUInt32BE(Number(sectors), 32);
  map.writeUInt32BE(0xfffffffe, 36);
  const isoChecksum = crc32(iso);
  checksum(map, 64, isoChecksum);
  map.writeUInt32BE(2, 200);
  map.writeUInt32BE(0x80000005, 204);
  map.writeBigUInt64BE(sectors, 220);
  map.writeBigUInt64BE(BigInt(compressed.length), 236);
  map.writeUInt32BE(0xffffffff, 244);
  map.writeBigUInt64BE(sectors, 252);
  map.writeBigUInt64BE(BigInt(compressed.length), 268);
  const xml = Buffer.from(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>resource-fork</key><dict><key>blkx</key><array><dict>
<key>Attributes</key><string>0x0050</string>
<key>CFName</key><string>whole disk (ISO9660 : 0)</string>
<key>Name</key><string>whole disk (ISO9660 : 0)</string>
<key>ID</key><string>0</string>
<key>Data</key><data>${map.toString('base64')}</data>
</dict></array></dict></dict></plist>
`);
  const trailer = Buffer.alloc(512);
  trailer.write('koly');
  trailer.writeUInt32BE(4, 4);
  trailer.writeUInt32BE(trailer.length, 8);
  trailer.writeUInt32BE(1, 12);
  trailer.writeBigUInt64BE(BigInt(compressed.length), 32);
  trailer.writeUInt32BE(1, 56);
  trailer.writeUInt32BE(1, 60);
  randomBytes(16).copy(trailer, 64);
  checksum(trailer, 80, crc32(compressed));
  trailer.writeBigUInt64BE(BigInt(compressed.length), 216);
  trailer.writeBigUInt64BE(BigInt(xml.length), 224);
  checksum(trailer, 352, crc32(map.subarray(72, 76)));
  trailer.writeUInt32BE(2, 488);
  trailer.writeBigUInt64BE(sectors, 492);
  return Buffer.concat([compressed, xml, trailer]);
}

function verifyImage(image, expectedIso) {
  const trailer = image.subarray(-512);
  assert.equal(trailer.toString('ascii', 0, 4), 'koly');
  const size = Number(trailer.readBigUInt64BE(32));
  const data = image.subarray(0, size);
  const xmlStart = Number(trailer.readBigUInt64BE(216));
  const xmlSize = Number(trailer.readBigUInt64BE(224));
  assert.equal(xmlStart, size);
  assert.equal(xmlStart + xmlSize + 512, image.length);
  assert.equal(crc32(data), trailer.readUInt32BE(88));
  const map = Buffer.from(image.toString('utf8', xmlStart, xmlStart + xmlSize).match(/<data>([^<]+)<\/data>/)[1], 'base64');
  const offset = Number(map.readBigUInt64BE(228));
  const length = Number(map.readBigUInt64BE(236));
  assert.equal(map.toString('ascii', 0, 4), 'mish');
  assert.equal(map.readUInt32BE(204), 0x80000005);
  const unpacked = inflateSync(data.subarray(offset, offset + length));
  assert(unpacked.equals(expectedIso));
  assert.equal(crc32(unpacked), map.readUInt32BE(72));
  assert.equal(crc32(map.subarray(72, 76)), trailer.readUInt32BE(360));
}

const scratch = mkdtempSync(join(tmpdir(), 'create-industrial-dmg-'));
try {
  const iso = buildIso(scratch);
  const image = wrapImage(iso);
  verifyImage(image, iso);
  writeFileSync(destination, image);
  console.log(destination);
} finally {
  for (const file of ['app.tar', 'launcher.iso']) rmSync(join(scratch, file), { force: true });
  rmdirSync(scratch);
}
