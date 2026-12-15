import express from 'express';
import fs from 'fs';
import path from 'path';
import JSZip from 'jszip';
import { createServer as createViteServer } from 'vite';

const ROOT_DIR = process.cwd();
const MOD_ROOT = path.join(ROOT_DIR, 'mod_project', 'CareerMode');
const TREE_PATH = path.join(MOD_ROOT, 'CareerMode', 'Data', 'career_tech_tree.json');
const ALIASES_PATH = path.join(MOD_ROOT, 'CareerMode', 'Data', 'part_aliases.json');
const SCIENCE_PLAN_PATH = path.join(MOD_ROOT, 'docs', 'SCIENCE_PLAN.md');
const CATALOG_PATH = path.join(ROOT_DIR, 'data', 'part_catalog.txt');

interface CatalogEntry {
  variantId: string;
  partName: string;
  displayName: string;
  cost: number;
}

function parseCatalog(): { entries: CatalogEntry[] } {
  if (!fs.existsSync(CATALOG_PATH)) {
    return { entries: [] };
  }
  const raw = fs.readFileSync(CATALOG_PATH, 'utf-8');
  const entries: CatalogEntry[] = [];

  for (const line of raw.split(/\r?\n/)) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const cols = trimmed.split('|').map((s) => s.trim());
    if (cols.length < 4) continue;
    const [variantId, partName, displayName, costStr] = cols;
    entries.push({
      variantId,
      partName,
      displayName,
      cost: Number(costStr) || 0,
    });
  }

  return { entries };
}

function collectModFiles(dir: string, baseDir: string, out: { path: string; content: string }[]) {
  if (!fs.existsSync(dir)) return;
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      collectModFiles(full, baseDir, out);
    } else {
      const rel = path.relative(baseDir, full).replace(/\\/g, '/');
      out.push({
        path: rel,
        content: fs.readFileSync(full, 'utf-8'),
      });
    }
  }
}

async function startServer() {
  const app = express();
  app.use(express.json({ limit: '5mb' }));

  app.get('/api/workspace', (_req, res) => {
    try {
      const tree = JSON.parse(fs.readFileSync(TREE_PATH, 'utf-8'));
      const aliases = JSON.parse(fs.readFileSync(ALIASES_PATH, 'utf-8'));
      const sciencePlan = fs.existsSync(SCIENCE_PLAN_PATH) ? fs.readFileSync(SCIENCE_PLAN_PATH, 'utf-8') : '';
      const catalog = parseCatalog();
      const files: { path: string; content: string }[] = [];
      collectModFiles(MOD_ROOT, MOD_ROOT, files);
      files.sort((a, b) => a.path.localeCompare(b.path));
      res.json({ tree, aliases, sciencePlan, catalog, files });
    } catch (err) {
      res.status(500).json({ error: err instanceof Error ? err.message : 'Failed to load workspace' });
    }
  });

  app.put('/api/aliases', (req, res) => {
    try {
      const body = req.body;
      if (!body || typeof body !== 'object' || Array.isArray(body)) {
        res.status(400).json({ error: 'Expected JSON object for part_aliases.json' });
        return;
      }
      fs.writeFileSync(ALIASES_PATH, JSON.stringify(body, null, 2) + '\n', 'utf-8');
      res.json({ ok: true, count: Object.keys(body).length });
    } catch (err) {
      res.status(500).json({ error: err instanceof Error ? err.message : 'Failed to save aliases' });
    }
  });

  app.put('/api/tree', (req, res) => {
    try {
      const body = req.body;
      if (!body || typeof body !== 'object' || !Array.isArray(body.elements)) {
        res.status(400).json({ error: 'Expected career_tech_tree.json object with elements array' });
        return;
      }
      fs.writeFileSync(TREE_PATH, JSON.stringify(body, null, 2) + '\n', 'utf-8');
      res.json({ ok: true, count: body.elements.length });
    } catch (err) {
      res.status(500).json({ error: err instanceof Error ? err.message : 'Failed to save tech tree' });
    }
  });

  app.get('/api/download/zip', async (_req, res) => {
    try {
      const zip = new JSZip();
      const files: { path: string; content: string }[] = [];
      collectModFiles(MOD_ROOT, MOD_ROOT, files);
      for (const f of files) {
        zip.file(`CareerMode/${f.path}`, f.content);
      }
      const buffer = await zip.generateAsync({ type: 'nodebuffer', compression: 'DEFLATE' });
      res.setHeader('Content-Type', 'application/zip');
      res.setHeader('Content-Disposition', 'attachment; filename="CareerMode_Updated.zip"');
      res.send(buffer);
    } catch (err) {
      res.status(500).json({ error: err instanceof Error ? err.message : 'Failed to build zip' });
    }
  });

  app.get('/api/download/aliases', (_req, res) => {
    res.setHeader('Content-Type', 'application/json');
    res.setHeader('Content-Disposition', 'attachment; filename="part_aliases.json"');
    res.send(fs.readFileSync(ALIASES_PATH, 'utf-8'));
  });

  app.get('/api/download/tree', (_req, res) => {
    res.setHeader('Content-Type', 'application/json');
    res.setHeader('Content-Disposition', 'attachment; filename="career_tech_tree.json"');
    res.send(fs.readFileSync(TREE_PATH, 'utf-8'));
  });

  if (process.env.NODE_ENV === 'production') {
    const distDir = path.join(ROOT_DIR, 'dist');
    app.use(express.static(distDir));
    app.get('*', (_req, res) => {
      res.sendFile(path.join(distDir, 'index.html'));
    });
  } else {
    const vite = await createViteServer({
      server: { middlewareMode: true },
      appType: 'spa',
    });
    app.use(vite.middlewares);
  }

  app.listen(3000, '0.0.0.0', () => {
    console.log('SFS Career Mode Workbench listening on http://0.0.0.0:3000');
  });
}

startServer();
