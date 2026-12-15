import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import type { CatalogEntry, ModFile, TechTreeFile } from '../types';
import {
  SCIENCE_INSTRUMENTS,
  analyzeBlueprintConnectivity,
  computeInstrumentYield,
  extractCompositeBlueprintsFromFiles,
  parseBlueprint,
} from './compositeParts';

const ROOT_DIR = process.cwd();
const BLUEPRINTS_DIR = path.join(ROOT_DIR, 'mod_project', 'CareerMode', 'CareerMode', 'Blueprints');
const CATALOG_PATH = path.join(ROOT_DIR, 'data', 'part_catalog.txt');
const TREE_PATH = path.join(ROOT_DIR, 'mod_project', 'CareerMode', 'CareerMode', 'Data', 'career_tech_tree.json');

function loadCatalog(): CatalogEntry[] {
  const raw = fs.readFileSync(CATALOG_PATH, 'utf-8');
  const entries: CatalogEntry[] = [];
  for (const line of raw.split(/\r?\n/)) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) continue;
    const cols = trimmed.split('|').map((s) => s.trim());
    if (cols.length < 4) continue;
    entries.push({
      variantId: cols[0],
      partName: cols[1],
      displayName: cols[2],
      cost: Number(cols[3]) || 0,
    });
  }
  return entries;
}

test('all 6 composite blueprint files parse, connect as single graphs, and use valid SFS 1.7 non-control parts', () => {
  const catalog = loadCatalog();
  const validPartNames = new Set(catalog.map((c) => c.partName));
  const forbiddenSubParts = new Set(['Capsule', 'CapsuleNew', 'Probe', 'RA Capsule', 'Docking Port']);

  const modFiles: ModFile[] = fs
    .readdirSync(BLUEPRINTS_DIR)
    .filter((f) => f.endsWith('.bp'))
    .map((f) => ({
      path: `CareerMode/Blueprints/${f}`,
      content: fs.readFileSync(path.join(BLUEPRINTS_DIR, f), 'utf-8'),
    }));

  const extracted = extractCompositeBlueprintsFromFiles(modFiles);
  assert.equal(extracted.size, 6, 'Expected 6 extracted composite science blueprints');

  for (const spec of SCIENCE_INSTRUMENTS) {
    const bp = extracted.get(spec.partId);
    assert.ok(bp, `Missing parsed blueprint for ${spec.partId}`);
    assert.ok(bp.parts.length >= 1, `${spec.partId} should have >= 1 sub-part`);

    const report = analyzeBlueprintConnectivity(bp);
    assert.equal(report.isConnected, true, `${spec.partId} must form a single connected component`);
    assert.equal(report.componentCount, 1, `${spec.partId} componentCount must equal 1`);

    for (const sub of bp.parts) {
      assert.ok(
        validPartNames.has(sub.partName),
        `${spec.blueprintFile} references unknown SFS 1.7 part '${sub.partName}'`
      );
      assert.equal(
        forbiddenSubParts.has(sub.partName),
        false,
        `${spec.blueprintFile} must not include control/docking part '${sub.partName}'`
      );
    }
  }
});

test('parseBlueprint returns null on invalid JSON or empty parts', () => {
  assert.equal(parseBlueprint('not json'), null);
  assert.equal(parseBlueprint('{"parts":[]}'), null);
});

test('career_tech_tree.json wires Thermometer starter and all 5 named Science tiles cleanly without overlapping coordinates', () => {
  const tree: TechTreeFile = JSON.parse(fs.readFileSync(TREE_PATH, 'utf-8'));
  const tiles = tree.elements.filter((el) => el.kind === 'tile');
  const tileByName = new Map(tiles.map((t) => [t.name_ID, t]));

  const coords = new Set<string>();
  for (const t of tiles) {
    const key = `${t.anchor.x},${t.anchor.y}`;
    assert.equal(coords.has(key), false, `Duplicate tile anchor coordinate ${key} at ${t.name_ID}`);
    coords.add(key);

    if (t.parent_Name_ID) {
      assert.ok(tileByName.has(t.parent_Name_ID), `${t.name_ID} missing parent ${t.parent_Name_ID}`);
    }
    for (const req of t.also_requires ?? []) {
      assert.ok(tileByName.has(req), `${t.name_ID} missing also_requires ${req}`);
    }
  }

  const starterTile = tileByName.get('Starting [Free]');
  assert.ok(starterTile, 'Missing Starting [Free]');
  const thermoEntry = starterTile.parts.find((p) => p.id === 'cp_sci_thermometer');
  assert.ok(thermoEntry, 'Starting [Free] must include cp_sci_thermometer');
  assert.equal(thermoEntry.cost_k, 0);

  let prevSci = 0;
  let prevCost = 0;
  for (const spec of SCIENCE_INSTRUMENTS.slice(1)) {
    const tile = tileByName.get(spec.tileName);
    assert.ok(tile, `Missing tile ${spec.tileName}`);
    assert.equal(tile.parts.length, 1);
    assert.equal(tile.parts[0].id, spec.runtimePartName);
    assert.equal(tile.parts[0].cost_k, spec.cost_k);
    assert.equal(tile.science_cost, spec.scienceUnlockCost);
    assert.ok((tile.science_cost ?? 0) > prevSci, `${spec.tileName} science_cost must rise strictly`);
    assert.ok(tile.parts[0].cost_k > prevCost, `${spec.tileName} cost_k must rise strictly`);
    prevSci = tile.science_cost ?? 0;
    prevCost = tile.parts[0].cost_k;
  }
});

test('computeInstrumentYield applies specialty vs base multipliers and repeat decay', () => {
  const barometer = SCIENCE_INSTRUMENTS.find((s) => s.partId === 'sci_barometer_pod')!;
  const moonAtmo = computeInstrumentYield(100, barometer, 'lower_atmo', 0.25, 3);
  assert.equal(moonAtmo.isSpecialty, true);
  assert.equal(moonAtmo.multiplier, 1.8);
  assert.equal(moonAtmo.firstSurvey, 180);
  assert.deepEqual(moonAtmo.repeats, [45, 23, 15]);
  assert.equal(moonAtmo.totalMax, 263);

  const deepSpace = SCIENCE_INSTRUMENTS.find((s) => s.partId === 'sci_deep_scanner')!;
  const moonLanded = computeInstrumentYield(100, deepSpace, 'landed', 0.25, 3);
  assert.equal(moonLanded.isSpecialty, false);
  assert.equal(moonLanded.multiplier, 2.4);
  assert.equal(moonLanded.firstSurvey, 240);

  const baseline = computeInstrumentYield(15, null, 'landed', 0.25, 0);
  assert.equal(baseline.firstSurvey, 15);
  assert.deepEqual(baseline.repeats, []);
  assert.equal(baseline.totalMax, 15);
});
