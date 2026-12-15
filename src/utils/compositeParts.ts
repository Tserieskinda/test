import type { ModFile } from '../types';

export interface ScienceInstrumentInfo {
  partId: string;
  runtimePartName: string;
  displayName: string;
  shortLabel: string;
  tileName: string;
  cost_k: number;
  mass_t: number;
  scienceUnlockCost: number;
  baseMultiplier: number;
  specialtyMultiplier: number;
  specialtySituations: string[];
  specialtySummary: string;
  blueprintFile: string;
  description: string;
}

export const SCIENCE_INSTRUMENTS: ScienceInstrumentInfo[] = [
  {
    partId: 'sci_thermometer',
    runtimePartName: 'cp_sci_thermometer',
    displayName: 'Thermometer',
    shortLabel: 'Thermometer',
    tileName: 'Starting [Free]',
    cost_k: 0,
    mass_t: 0.08,
    scienceUnlockCost: 0,
    baseMultiplier: 1.1,
    specialtyMultiplier: 1.4,
    specialtySituations: ['lower_atmo', 'upper_atmo', 'landed'],
    specialtySummary: 'Atmo & Landed',
    blueprintFile: 'sci_thermometer.bp',
    description:
      'Lightweight starter thermal sensor unlocked free from the beginning. Click or stage in flight to record atmospheric and surface temperature readings.',
  },
  {
    partId: 'sci_barometer_pod',
    runtimePartName: 'cp_sci_barometer_pod',
    displayName: 'Barometric & Weather Sensor',
    shortLabel: 'Barometer',
    tileName: 'Atmospheric Telemetry',
    cost_k: 3.2,
    mass_t: 0.15,
    scienceUnlockCost: 10,
    baseMultiplier: 1.25,
    specialtyMultiplier: 1.8,
    specialtySituations: ['lower_atmo', 'upper_atmo', 'landed'],
    specialtySummary: 'Atmo & Landed',
    blueprintFile: 'sci_barometer_pod.bp',
    description:
      'Compact composite atmospheric probe. Click or stage in flight to record boosted atmospheric and surface pressure readings.',
  },
  {
    partId: 'sci_magnetometer',
    runtimePartName: 'cp_sci_magnetometer',
    displayName: 'Orbital Magnetometer Boom',
    shortLabel: 'Magnetometer',
    tileName: 'Orbital Magnetometry',
    cost_k: 6.8,
    mass_t: 0.35,
    scienceUnlockCost: 55,
    baseMultiplier: 1.5,
    specialtyMultiplier: 2.1,
    specialtySituations: ['low_orbit', 'high_orbit', 'flyby'],
    specialtySummary: 'Orbit & Flyby',
    blueprintFile: 'sci_magnetometer.bp',
    description:
      'Solar-winged structural magnetometer mast tuned for Low Orbit, High Orbit, and planetary Flyby magnetic surveys.',
  },
  {
    partId: 'sci_surface_drill',
    runtimePartName: 'cp_sci_surface_drill',
    displayName: 'Planetary Core Sampler',
    shortLabel: 'Core Drill',
    tileName: 'Planetary Core Drilling',
    cost_k: 11.5,
    mass_t: 0.85,
    scienceUnlockCost: 145,
    baseMultiplier: 1.35,
    specialtyMultiplier: 2.5,
    specialtySituations: ['landed'],
    specialtySummary: 'Landed',
    blueprintFile: 'sci_surface_drill.bp',
    description:
      'Rotary core drill assembly delivering high-value off-world surface core samples.',
  },
  {
    partId: 'sci_materials_bay',
    runtimePartName: 'cp_sci_materials_bay',
    displayName: 'Microgravity Materials Lab',
    shortLabel: 'Materials Lab',
    tileName: 'Microgravity Laboratories',
    cost_k: 18.0,
    mass_t: 1.2,
    scienceUnlockCost: 420,
    baseMultiplier: 1.9,
    specialtyMultiplier: 2.75,
    specialtySituations: ['low_orbit', 'high_orbit', 'suborbital'],
    specialtySummary: 'Space & Suborbital',
    blueprintFile: 'sci_materials_bay.bp',
    description:
      'Pressurized specimen chamber with dual solar wings built for sustained orbital and suborbital exposure runs.',
  },
  {
    partId: 'sci_deep_scanner',
    runtimePartName: 'cp_sci_deep_scanner',
    displayName: 'Deep-Space Spectrometer Array',
    shortLabel: 'Spectrometer',
    tileName: 'Deep-Space Spectrometry',
    cost_k: 28.5,
    mass_t: 1.65,
    scienceUnlockCost: 780,
    baseMultiplier: 2.4,
    specialtyMultiplier: 3.25,
    specialtySituations: ['high_orbit', 'flyby', 'lower_atmo', 'upper_atmo'],
    specialtySummary: 'Deep Space & Atmo',
    blueprintFile: 'sci_deep_scanner.bp',
    description:
      'Cryo-cooled dish and prism spectrometer unlocking top-tier planetary flyby, high-orbit, and atmospheric science.',
  },
];

export const INSTRUMENT_BY_ID = new Map<string, ScienceInstrumentInfo>(
  SCIENCE_INSTRUMENTS.flatMap((inst) => [
    [inst.partId, inst],
    [inst.runtimePartName, inst],
  ])
);

export interface RawBlueprintPart {
  n: string;
  p?: { x?: number; y?: number };
  o?: { x?: number; y?: number; z?: number };
  N?: Record<string, number>;
  T?: { color_tex?: string; shape_tex?: string; color_a?: string };
}

export interface RawBlueprint {
  center?: number;
  parts?: RawBlueprintPart[];
  joints?: Array<{ a: number; b: number }>;
}

export interface NormalizedSubPart {
  index: number;
  partName: string;
  x: number;
  y: number;
  width: number;
  height: number;
  hitWidth: number;
  hitHeight: number;
  scaleX: number;
  scaleY: number;
  rotationDeg: number;
  colorTex: string;
  colorHex?: string;
}

export interface BlueprintBounds {
  minX: number;
  maxX: number;
  minY: number;
  maxY: number;
  width: number;
  height: number;
  centerX: number;
  centerY: number;
}

export interface ParsedBlueprint {
  parts: NormalizedSubPart[];
  joints: Array<{ a: number; b: number }>;
  bounds: BlueprintBounds;
}

export interface ConnectivityReport {
  partCount: number;
  jointCount: number;
  componentCount: number;
  isConnected: boolean;
}

function estimateBaseDimensions(partName: string, nVars: Record<string, number>): { width: number; height: number; rawWidth: number; rawHeight: number } {
  const widthA = typeof nVars.width_a === 'number' ? nVars.width_a : undefined;
  const widthB = typeof nVars.width_b === 'number' ? nVars.width_b : undefined;
  const widthOrig = typeof nVars.width_original === 'number' ? nVars.width_original : undefined;
  const rawWidth =
    widthOrig ??
    (widthA !== undefined && widthB !== undefined ? Math.max(widthA, widthB) : widthA ?? widthB ?? 0.65);

  let rawHeight = typeof nVars.height === 'number' ? nVars.height : 0.7;

  if (partName.startsWith('Solar Array')) {
    rawHeight = typeof nVars.height === 'number' ? nVars.height : 1.4;
  } else if (partName.startsWith('Heat Shield')) {
    rawHeight = typeof nVars.height === 'number' ? nVars.height : 0.3;
  }

  return {
    width: Math.max(0.01, rawWidth),
    height: Math.max(0.01, rawHeight),
    rawWidth: Math.max(0.15, rawWidth),
    rawHeight: Math.max(0.15, rawHeight),
  };
}

function parseColorHex(colorA?: string): string | undefined {
  if (!colorA) return undefined;
  const hexMatch = colorA.match(/^([0-9a-fA-F]{6})/);
  return hexMatch ? `#${hexMatch[1]}` : undefined;
}

export function parseBlueprint(rawJson: string): ParsedBlueprint | null {
  try {
    const raw: RawBlueprint = JSON.parse(rawJson);
    const rawParts = Array.isArray(raw.parts) ? raw.parts : [];
    if (rawParts.length === 0) return null;

    const parts: NormalizedSubPart[] = rawParts.map((rp, index) => {
      const nVars = rp.N ?? {};
      const dims = estimateBaseDimensions(rp.n ?? '', nVars);
      const scaleX = typeof rp.o?.x === 'number' ? rp.o.x : 1;
      const scaleY = typeof rp.o?.y === 'number' ? rp.o.y : 1;
      const rotationDeg = typeof rp.o?.z === 'number' ? rp.o.z : 0;

      return {
        index,
        partName: rp.n ?? 'Unknown',
        x: typeof rp.p?.x === 'number' ? rp.p.x : 0,
        y: typeof rp.p?.y === 'number' ? rp.p.y : 0,
        width: Math.max(0.04, dims.width * Math.abs(scaleX)),
        height: Math.max(0.04, dims.height * Math.abs(scaleY)),
        hitWidth: dims.rawWidth * (Math.abs(scaleX) > 0.01 ? Math.abs(scaleX) : 1),
        hitHeight: dims.rawHeight * (Math.abs(scaleY) > 0.01 ? Math.abs(scaleY) : 1),
        scaleX,
        scaleY,
        rotationDeg,
        colorTex: rp.T?.color_tex ?? 'Color_White',
        colorHex: parseColorHex(rp.T?.color_a),
      };
    });

    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;

    for (const p of parts) {
      const rad = (p.rotationDeg * Math.PI) / 180;
      const cos = Math.abs(Math.cos(rad));
      const sin = Math.abs(Math.sin(rad));
      const halfW = (p.width * cos + p.height * sin) * 0.5;
      const halfH = (p.width * sin + p.height * cos) * 0.5;
      minX = Math.min(minX, p.x - halfW);
      maxX = Math.max(maxX, p.x + halfW);
      minY = Math.min(minY, p.y - halfH);
      maxY = Math.max(maxY, p.y + halfH);
    }

    const joints = (Array.isArray(raw.joints) ? raw.joints : []).filter(
      (j) =>
        typeof j?.a === 'number' &&
        typeof j?.b === 'number' &&
        j.a >= 0 &&
        j.a < parts.length &&
        j.b >= 0 &&
        j.b < parts.length &&
        j.a !== j.b
    );

    return {
      parts,
      joints,
      bounds: {
        minX,
        maxX,
        minY,
        maxY,
        width: Math.max(0.2, maxX - minX),
        height: Math.max(0.2, maxY - minY),
        centerX: (minX + maxX) * 0.5,
        centerY: (minY + maxY) * 0.5,
      },
    };
  } catch {
    return null;
  }
}

export function analyzeBlueprintConnectivity(bp: ParsedBlueprint): ConnectivityReport {
  const n = bp.parts.length;
  if (n === 0) {
    return { partCount: 0, jointCount: 0, componentCount: 0, isConnected: false };
  }

  const adj: Set<number>[] = Array.from({ length: n }, () => new Set<number>());
  for (const j of bp.joints) {
    adj[j.a].add(j.b);
    adj[j.b].add(j.a);
  }

  // Mirror CompositeParts BlueprintCompiler proximity overlap graph (0.08m tolerance)
  const overlapTol = 0.08;
  const rects = bp.parts.map((p) => {
    const rad = (p.rotationDeg * Math.PI) / 180;
    const cos = Math.abs(Math.cos(rad));
    const sin = Math.abs(Math.sin(rad));
    const halfW = (p.hitWidth * cos + p.hitHeight * sin) * 0.5;
    const halfH = (p.hitWidth * sin + p.hitHeight * cos) * 0.5;
    return {
      xMin: p.x - halfW,
      xMax: p.x + halfW,
      yMin: p.y - halfH,
      yMax: p.y + halfH,
    };
  });

  for (let i = 0; i < n; i++) {
    const a = rects[i];
    for (let j = i + 1; j < n; j++) {
      const b = rects[j];
      const overlaps =
        a.xMin - overlapTol <= b.xMax &&
        a.xMax + overlapTol >= b.xMin &&
        a.yMin - overlapTol <= b.yMax &&
        a.yMax + overlapTol >= b.yMin;
      if (overlaps) {
        adj[i].add(j);
        adj[j].add(i);
      }
    }
  }

  const visited = new Uint8Array(n);
  let componentCount = 0;

  for (let start = 0; start < n; start++) {
    if (visited[start]) continue;
    componentCount++;
    const queue = [start];
    visited[start] = 1;
    while (queue.length > 0) {
      const cur = queue.shift()!;
      for (const next of adj[cur]) {
        if (!visited[next]) {
          visited[next] = 1;
          queue.push(next);
        }
      }
    }
  }

  return {
    partCount: n,
    jointCount: bp.joints.length,
    componentCount,
    isConnected: componentCount === 1,
  };
}

export function extractCompositeBlueprintsFromFiles(files: ModFile[]): Map<string, ParsedBlueprint> {
  const map = new Map<string, ParsedBlueprint>();
  for (const f of files) {
    const normalized = f.path.replace(/\\/g, '/');
    const match = normalized.match(/(?:^|\/)Blueprints\/([^/]+)\.bp$/i);
    if (!match) continue;
    const partId = match[1];
    const parsed = parseBlueprint(f.content);
    if (parsed) {
      map.set(partId, parsed);
    }
  }
  return map;
}

export function getInstrumentMultiplier(
  instrument: ScienceInstrumentInfo | null | undefined,
  situationKey: string
): { multiplier: number; isSpecialty: boolean } {
  if (!instrument) {
    return { multiplier: 1, isSpecialty: false };
  }
  const isSpecialty = instrument.specialtySituations.includes(situationKey);
  return {
    multiplier: isSpecialty ? instrument.specialtyMultiplier : instrument.baseMultiplier,
    isSpecialty,
  };
}

export function computeInstrumentYield(
  baseSci: number,
  instrument: ScienceInstrumentInfo | null | undefined,
  situationKey: string,
  repeatFraction = 0.4,
  maxRepeats = 4
): { firstSurvey: number; repeats: number[]; totalMax: number; multiplier: number; isSpecialty: boolean } {
  const { multiplier, isSpecialty } = getInstrumentMultiplier(instrument, situationKey);
  const scaled = baseSci * multiplier;
  const firstSurvey = Math.round(scaled);
  const repeats: number[] = [];
  for (let i = 0; i < maxRepeats; i++) {
    repeats.push(Math.max(1, Math.round((scaled * repeatFraction) / (i + 1))));
  }
  const totalMax = firstSurvey + repeats.reduce((acc, v) => acc + v, 0);
  return { firstSurvey, repeats, totalMax, multiplier, isSpecialty };
}
