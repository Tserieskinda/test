import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import type { CatalogEntry, TechTreeFile } from '../types';
import { resolveAllTreeParts, resolvePart } from './resolveParts';

const ROOT_DIR = process.cwd();
const TREE_PATH = path.join(ROOT_DIR, 'mod_project', 'CareerMode', 'CareerMode', 'Data', 'career_tech_tree.json');
const ALIASES_PATH = path.join(ROOT_DIR, 'mod_project', 'CareerMode', 'CareerMode', 'Data', 'part_aliases.json');
const CATALOG_PATH = path.join(ROOT_DIR, 'data', 'part_catalog.txt');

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

test('resolveAllTreeParts resolves all career tree parts including 6 composite science parts with zero unresolved', () => {
  const tree: TechTreeFile = JSON.parse(fs.readFileSync(TREE_PATH, 'utf-8'));
  const aliases: Record<string, string | string[]> = JSON.parse(fs.readFileSync(ALIASES_PATH, 'utf-8'));
  const catalog = loadCatalog();

  const resolved = resolveAllTreeParts(tree, aliases, catalog);
  const unresolved = resolved.filter((r) => r.status === 'unresolved');
  const composite = resolved.filter((r) => r.status === 'composite');

  assert.equal(
    unresolved.length,
    0,
    `Expected zero unresolved parts, found: ${unresolved.map((u) => u.builderId).join(', ')}`
  );
  assert.equal(composite.length, 6, 'Expected 6 composite science blueprint parts resolved');

  const astro = resolved.find((r) => r.builderId === 'Astronaut');
  const backpack = resolved.find((r) => r.builderId === 'Astronaut Backpack Docking Port');
  const bottom = resolved.find((r) => r.builderId === 'Astronaut Bottom Docking Port');
  const crewSeat = resolved.find((r) => r.builderId === 'Crew Seat');
  const landerCan = resolved.find((r) => r.builderId === 'Lander Can');

  assert.equal(astro?.status, 'aliased');
  assert.equal(backpack?.status, 'aliased');
  assert.equal(bottom?.status, 'aliased');
  assert.equal(crewSeat?.status, 'optional');
  assert.equal(landerCan?.status, 'optional');

  assert.equal(tree.economy?.repeat_fraction, 0.4);
  assert.equal(tree.economy?.max_repeats, 4);
  assert.equal(tree.economy?.recovery_refund?.at_space_center, 0.9);
  assert.equal(tree.economy?.recovery_refund?.elsewhere_on_earth, 0.65);
  assert.equal(tree.economy?.bodies?.Earth?.sci?.low_orbit, 90);
  assert.equal(tree.economy?.bodies?.Moon?.sci?.landed, 235);

  const basicParts = tree.elements.find((e) => e.name_ID === 'Basic Parts');
  const survival = tree.elements.find((e) => e.name_ID === 'Survival');
  const landing = tree.elements.find((e) => e.name_ID === 'Landing');
  assert.equal(basicParts?.science_cost, 14);
  assert.equal(survival?.science_cost, 55);
  assert.equal(landing?.science_cost, 140);
});

test('resolvePart resolves cp_sci_surface_drill as composite runtime variant', () => {
  const res = resolvePart('cp_sci_surface_drill', 'Planetary Core Sampler', 'Planetary Core Drilling', {}, []);
  assert.equal(res.status, 'composite');
  assert.deepEqual(res.matchedVariants, ['cp_sci_surface_drill_0_0']);
});

test('resolvePart resolves optional Crew Seat to aliased when present in runtime catalog', () => {
  const aliases = { 'Crew Seat': ['Crew Seat_0_0', 'Crew_New_0_0', 'Crew Seat', 'Crew_New', '__optional'] };
  const modCatalog: CatalogEntry[] = [
    { variantId: 'Crew_New_0_0', partName: 'Crew_New', displayName: 'Crew Seat', cost: 0 },
  ];
  const res = resolvePart('Crew Seat', 'Crew Seat', 'Survival', aliases, modCatalog);
  assert.equal(res.status, 'aliased');
  assert.deepEqual(res.matchedVariants, ['Crew_New_0_0']);
});
