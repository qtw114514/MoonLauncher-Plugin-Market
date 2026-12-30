import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const baseUrl = 'https://raw.githubusercontent.com/qtw114514/MoonLauncher-Plugin-Market/main';

function stripJsonc(text) {
  let out = '';
  let inString = false;
  let escaped = false;
  let inLine = false;
  let inBlock = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    const n = text[i + 1];
    if (inLine) {
      if (c === '\n') { inLine = false; out += c; }
      continue;
    }
    if (inBlock) {
      if (c === '*' && n === '/') { inBlock = false; i++; }
      continue;
    }
    if (inString) {
      out += c;
      if (escaped) escaped = false;
      else if (c === '\\') escaped = true;
      else if (c === '"') inString = false;
      continue;
    }
    if (c === '"') { inString = true; out += c; continue; }
    if (c === '/' && n === '/') { inLine = true; i++; continue; }
    if (c === '/' && n === '*') { inBlock = true; i++; continue; }
    out += c;
  }
  return out.replace(/,\s*([}\]])/g, '$1');
}

const resources = [];
for (const tier of ['l0', 'l1']) {
  const dir = path.join(root, 'packages', tier);
  if (!fs.existsSync(dir)) continue;
  for (const file of fs.readdirSync(dir).filter(f => f.endsWith('.mlp')).sort()) {
    const full = path.join(dir, file);
    const buf = fs.readFileSync(full);
    const isZip = buf[0] === 0x50 && buf[1] === 0x4b;
    const manifest = isZip
      ? JSON.parse(fs.readFileSync(path.join(dir, file.replace(/\.mlp$/, '.meta.json')), 'utf8'))
      : JSON.parse(stripJsonc(buf.toString('utf8')));
    const kind = String(manifest.kind || tier).toLowerCase();
    if (kind !== tier) throw new Error(`${file}: kind ${kind} 与目录 ${tier} 不一致`);
    const widget = (manifest.primitives || []).find(p => p.type === 'widget');
    const rel = `packages/${tier}/${file}`;
    const slots = (widget && widget.slots ? Object.keys(widget.slots) : []);
    const declaredSlot = widget && widget.slot ? widget.slot : null;
    resources.push({
      id: manifest.id,
      name: manifest.name || (widget && widget.title) || manifest.id,
      category: kind.toUpperCase(),
      kind,
      version: manifest.version,
      author: manifest.author || "MoonLauncher",
      description: manifest.description || (widget && widget.description) || '',
      purpose: manifest.description || (widget && widget.description) || '',
      fileName: file,
      url: `${baseUrl}/${rel}`,
      sha256: crypto.createHash('sha256').update(buf).digest('hex'),
      size: buf.length,
      slots: declaredSlot ? [declaredSlot] : slots,
      permissions: manifest.permissions || [],
      networkDomains: (manifest.permissions || []).filter(p => p.type === 'network').map(p => p.domain)
    });
  }
}

resources.sort((a, b) => a.category.localeCompare(b.category) || a.id.localeCompare(b.id));
const index = { schema: 1, updatedAt: new Date().toISOString().slice(0, 10), resources };
fs.writeFileSync(path.join(root, 'index.json'), JSON.stringify(index, null, 2) + '\n');
console.log(`indexed ${resources.length} resources`);
