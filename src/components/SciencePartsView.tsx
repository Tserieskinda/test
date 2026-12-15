import { useMemo, useState } from 'react';
import { ArrowUpRight } from 'lucide-react';
import type { ModFile, TechTreeFile } from '../types';
import {
  SCIENCE_INSTRUMENTS,
  analyzeBlueprintConnectivity,
  computeInstrumentYield,
  extractCompositeBlueprintsFromFiles,
  type NormalizedSubPart,
  type ParsedBlueprint,
} from '../utils/compositeParts';

interface SciencePartsViewProps {
  tree: TechTreeFile;
  files: ModFile[];
  onInspectTile?: (tileName: string) => void;
}

const SITUATION_ORDER: Array<{ key: string; label: string }> = [
  { key: 'landed', label: 'Landed' },
  { key: 'lower_atmo', label: 'Lower Atmosphere' },
  { key: 'upper_atmo', label: 'Upper Atmosphere' },
  { key: 'suborbital', label: 'Suborbital' },
  { key: 'flyby', label: 'Flyby' },
  { key: 'low_orbit', label: 'Low Orbit' },
  { key: 'high_orbit', label: 'High Orbit' },
];

function getTextureFill(colorTex: string, partName: string, colorHex?: string): { fill: string; stroke: string } {
  if (partName.startsWith('Glass Structural')) {
    return { fill: 'rgba(56, 189, 248, 0.28)', stroke: '#7DD3FC' };
  }
  if (colorHex) {
    return { fill: colorHex, stroke: '#CBD5E1' };
  }
  switch (colorTex) {
    case 'Color_Orange':
      return { fill: '#D97706', stroke: '#FBBF24' };
    case 'Color_Black':
      return { fill: '#1E293B', stroke: '#475569' };
    case 'Color_Gray':
      return { fill: '#475569', stroke: '#94A3B8' };
    case 'Metal':
      return { fill: '#64748B', stroke: '#CBD5E1' };
    case 'Array':
      return { fill: '#0F3B68', stroke: '#38BDF8' };
    case 'Color_White':
    default:
      return { fill: '#E2E8F0', stroke: '#94A3B8' };
  }
}

function SubPartShape({
  part,
  scalePx,
}: {
  part: NormalizedSubPart;
  scalePx: number;
}) {
  const w = part.width * scalePx;
  const h = part.height * scalePx;
  const { fill, stroke } = getTextureFill(part.colorTex, part.partName, part.colorHex);

  if (part.partName.startsWith('Cone')) {
    const isRound = part.partName.includes('Round');
    const pathD = isRound
      ? `M ${-w / 2} ${h / 2} Q 0 ${-h * 0.9} ${w / 2} ${h / 2} Z`
      : `M ${-w / 2} ${h / 2} L 0 ${-h / 2} L ${w / 2} ${h / 2} Z`;
    return <path d={pathD} fill={fill} stroke={stroke} strokeWidth={1.5} />;
  }

  if (part.partName.startsWith('Heat Shield')) {
    const pathD = `M ${-w / 2} ${-h * 0.2} Q 0 ${h * 0.85} ${w / 2} ${-h * 0.2} L ${w * 0.44} ${-h * 0.45} L ${-w * 0.44} ${-h * 0.45} Z`;
    return <path d={pathD} fill={fill} stroke={stroke} strokeWidth={1.5} />;
  }

  if (part.partName.startsWith('Landing Leg')) {
    return (
      <g>
        <rect
          x={-w * 0.3}
          y={-h / 2}
          width={w * 0.6}
          height={h}
          rx={2}
          fill={fill}
          stroke={stroke}
          strokeWidth={1.5}
        />
        <line
          x1={-w * 0.45}
          y1={h / 2}
          x2={w * 0.45}
          y2={h / 2}
          stroke={stroke}
          strokeWidth={2.5}
        />
      </g>
    );
  }

  if (part.partName.startsWith('Solar Array')) {
    return (
      <g>
        <rect
          x={-w / 2}
          y={-h / 2}
          width={w}
          height={h}
          rx={1}
          fill={fill}
          stroke={stroke}
          strokeWidth={1.5}
        />
        <line x1={0} y1={-h / 2} x2={0} y2={h / 2} stroke="rgba(125,211,252,0.45)" strokeWidth={1} />
        <line x1={-w / 2} y1={0} x2={w / 2} y2={0} stroke="rgba(125,211,252,0.45)" strokeWidth={1} />
      </g>
    );
  }

  if (part.partName.startsWith('Strut')) {
    return (
      <g>
        <rect
          x={-w / 2}
          y={-h / 2}
          width={w}
          height={h}
          fill={fill}
          stroke={stroke}
          strokeWidth={1.4}
        />
        <line x1={-w / 2} y1={-h / 2} x2={w / 2} y2={h / 2} stroke={stroke} strokeWidth={0.9} opacity={0.65} />
        <line x1={w / 2} y1={-h / 2} x2={-w / 2} y2={h / 2} stroke={stroke} strokeWidth={0.9} opacity={0.65} />
      </g>
    );
  }

  return (
    <rect
      x={-w / 2}
      y={-h / 2}
      width={w}
      height={h}
      rx={2}
      fill={fill}
      stroke={stroke}
      strokeWidth={1.5}
    />
  );
}

function BlueprintSchematic({
  blueprint,
  showJoints,
}: {
  blueprint: ParsedBlueprint | null;
  showJoints: boolean;
}) {
  if (!blueprint) {
    return (
      <div className="h-72 flex items-center justify-center text-xs text-slate-500">
        Blueprint JSON not found in Mod Source.
      </div>
    );
  }

  const svgW = 360;
  const svgH = 290;
  const pad = 34;
  const scalePx = Math.min(
    (svgW - pad * 2) / blueprint.bounds.width,
    (svgH - pad * 2) / blueprint.bounds.height
  );

  const mapPoint = (x: number, y: number) => ({
    sx: svgW / 2 + (x - blueprint.bounds.centerX) * scalePx,
    sy: svgH / 2 - (y - blueprint.bounds.centerY) * scalePx,
  });

  return (
    <svg
      viewBox={`0 0 ${svgW} ${svgH}`}
      className="w-full h-72 bg-[#07090E] border border-slate-800 rounded-md"
      role="img"
      aria-label="Composite Science Instrument Blueprint Schematic"
    >
      <defs>
        <pattern id="bp-grid" width="24" height="24" patternUnits="userSpaceOnUse">
          <path d="M 24 0 L 0 0 0 24" fill="none" stroke="rgba(148,163,184,0.08)" strokeWidth="1" />
        </pattern>
      </defs>
      <rect width={svgW} height={svgH} fill="url(#bp-grid)" />

      {/* Center axes */}
      <line x1={svgW / 2} y1={12} x2={svgW / 2} y2={svgH - 12} stroke="rgba(6,182,212,0.16)" strokeDasharray="4 4" />
      <line x1={12} y1={svgH / 2} x2={svgW - 12} y2={svgH / 2} stroke="rgba(6,182,212,0.16)" strokeDasharray="4 4" />

      {/* Sub-parts */}
      {blueprint.parts.map((part) => {
        const pt = mapPoint(part.x, part.y);
        return (
          <g
            key={part.index}
            transform={`translate(${pt.sx.toFixed(1)}, ${pt.sy.toFixed(1)}) rotate(${-part.rotationDeg})`}
          >
            <SubPartShape part={part} scalePx={scalePx} />
          </g>
        );
      })}

      {/* Explicit joints */}
      {showJoints &&
        blueprint.joints.map((j, idx) => {
          const pa = blueprint.parts[j.a];
          const pb = blueprint.parts[j.b];
          if (!pa || !pb) return null;
          const a = mapPoint(pa.x, pa.y);
          const b = mapPoint(pb.x, pb.y);
          return (
            <g key={idx}>
              <line
                x1={a.sx}
                y1={a.sy}
                x2={b.sx}
                y2={b.sy}
                stroke="#22D3EE"
                strokeWidth={1.3}
                strokeDasharray="3 3"
                opacity={0.85}
              />
              <circle cx={a.sx} cy={a.sy} r={2.4} fill="#22D3EE" />
              <circle cx={b.sx} cy={b.sy} r={2.4} fill="#22D3EE" />
            </g>
          );
        })}
    </svg>
  );
}

export function SciencePartsView({ tree, files, onInspectTile }: SciencePartsViewProps) {
  const [selectedId, setSelectedId] = useState(SCIENCE_INSTRUMENTS[0].partId);
  const [selectedBody, setSelectedBody] = useState('Moon');
  const [showJoints, setShowJoints] = useState(true);

  const blueprints = useMemo(() => extractCompositeBlueprintsFromFiles(files), [files]);

  const bodyNames = useMemo(() => {
    const names = Object.keys(tree.economy?.bodies ?? {});
    return names.length > 0 ? names : ['Earth', 'Moon', 'Mars'];
  }, [tree.economy?.bodies]);

  const activeBody = bodyNames.includes(selectedBody) ? selectedBody : bodyNames[0];
  const activeInstrument =
    SCIENCE_INSTRUMENTS.find((inst) => inst.partId === selectedId) ?? SCIENCE_INSTRUMENTS[0];
  const activeBlueprint = blueprints.get(activeInstrument.partId) ?? null;

  const connectivity = useMemo(
    () => (activeBlueprint ? analyzeBlueprintConnectivity(activeBlueprint) : null),
    [activeBlueprint]
  );

  const repeatFraction = Number(tree.economy?.repeat_fraction ?? 0.4);
  const maxRepeats = Number(tree.economy?.max_repeats ?? 4);

  const situationRows = useMemo(() => {
    const sciMap = tree.economy?.bodies?.[activeBody]?.sci ?? {};
    return SITUATION_ORDER.filter((s) => typeof sciMap[s.key] === 'number' && sciMap[s.key] > 0).map(
      (s) => {
        const base = Number(sciMap[s.key]);
        const effectiveMaxRepeats =
          activeBody === 'Earth' && s.key === 'landed' ? 0 : maxRepeats;
        const baseline = computeInstrumentYield(
          base,
          null,
          s.key,
          repeatFraction,
          effectiveMaxRepeats
        );
        const boosted = computeInstrumentYield(
          base,
          activeInstrument,
          s.key,
          repeatFraction,
          effectiveMaxRepeats
        );
        return {
          key: s.key,
          label: s.label,
          baseline,
          boosted,
          deltaFirst: boosted.firstSurvey - baseline.firstSurvey,
        };
      }
    );
  }, [tree.economy?.bodies, activeBody, activeInstrument, repeatFraction, maxRepeats]);

  return (
    <div className="flex-1 min-h-0 flex flex-col lg:flex-row">
      {/* Left Selector Rail */}
      <aside className="w-full lg:w-[344px] shrink-0 border-b lg:border-b-0 lg:border-r border-slate-800 bg-[#0B1018] p-4 overflow-y-auto">
        <div className="mb-3">
          <h1 className="text-base font-semibold text-white">Composite Science Parts</h1>
          <p className="mt-1 text-xs text-slate-400">
            6 BP-edited multi-part assemblies registered via CompositePartsAPI.
          </p>
        </div>

        <div className="space-y-1.5">
          {SCIENCE_INSTRUMENTS.map((inst, idx) => {
            const isSelected = inst.partId === activeInstrument.partId;
            const bp = blueprints.get(inst.partId);
            const conn = bp ? analyzeBlueprintConnectivity(bp) : null;

            return (
              <button
                key={inst.partId}
                type="button"
                onClick={() => setSelectedId(inst.partId)}
                className={`w-full text-left px-3 py-2.5 rounded-md border transition-colors ${
                  isSelected
                    ? 'bg-cyan-950/70 border-cyan-500/70 text-white'
                    : 'bg-[#0E131D] border-slate-800/90 text-slate-300 hover:border-slate-600'
                }`}
              >
                <div className="flex items-baseline justify-between gap-2">
                  <span className="text-sm font-semibold truncate">{inst.displayName}</span>
                  <span className="text-xs font-mono tabular-nums text-cyan-400 shrink-0">
                    {inst.specialtyMultiplier.toFixed(2)}x
                  </span>
                </div>
                <div className="mt-1 flex items-center gap-2 text-xs font-mono tabular-nums text-slate-400">
                  <span>{idx === 0 ? 'Starter' : `Tier ${idx}`}</span>
                  <span aria-hidden="true">·</span>
                  <span>{inst.mass_t.toFixed(2)}t</span>
                  <span aria-hidden="true">·</span>
                  <span>{inst.cost_k === 0 ? 'Free' : `$${(inst.cost_k * 1000).toLocaleString()}`}</span>
                  <span aria-hidden="true">·</span>
                  <span className={conn?.isConnected ? 'text-emerald-400' : 'text-amber-400'}>
                    {conn ? `${conn.partCount}p` : '—'}
                  </span>
                </div>
              </button>
            );
          })}
        </div>
      </aside>

      {/* Main Stage */}
      <div className="flex-1 min-h-0 overflow-y-auto p-6 space-y-6 bg-[#07090E]">
        <div className="max-w-[1180px] mx-auto space-y-6">
          {/* Header Telemetry Strip */}
          <div className="flex flex-wrap items-start justify-between gap-4 border-b border-slate-800 pb-4">
            <div>
              <div className="text-xs font-mono text-cyan-400">
                {activeInstrument.runtimePartName} · {activeInstrument.tileName}
              </div>
              <h2 className="mt-1 text-2xl font-bold tracking-tight text-white">
                {activeInstrument.displayName}
              </h2>
              <p className="mt-1.5 text-sm text-slate-400 max-w-2xl">
                {activeInstrument.description}
              </p>
            </div>

            {onInspectTile && (
              <button
                type="button"
                onClick={() => onInspectTile(activeInstrument.tileName)}
                className="flex items-center gap-1.5 px-3 py-2 text-xs font-medium bg-[#0E131D] border border-slate-700 hover:border-cyan-500 text-slate-100 rounded-md transition-colors whitespace-nowrap shrink-0"
              >
                Inspect in Tech Tree
                <ArrowUpRight className="w-3.5 h-3.5 text-cyan-400" />
              </button>
            )}
          </div>

          {/* Unboxed KPI Line */}
          <div className="grid grid-cols-2 sm:grid-cols-4 gap-4 border border-slate-800 bg-[#0E131D] rounded-md p-4">
            <div>
              <div className="text-xs text-slate-400">Base / Specialty Yield</div>
              <div className="mt-1 text-lg font-mono tabular-nums font-semibold text-white">
                {activeInstrument.baseMultiplier.toFixed(2)}x{' '}
                <span className="text-slate-500">/</span>{' '}
                <span className="text-cyan-400">
                  {activeInstrument.specialtyMultiplier.toFixed(2)}x
                </span>
              </div>
              <div className="text-xs text-slate-400 mt-0.5">
                {activeInstrument.specialtySummary}
              </div>
            </div>

            <div>
              <div className="text-xs text-slate-400">Tech Tree Unlock</div>
              <div className="mt-1 text-lg font-mono tabular-nums font-semibold text-amber-400">
                {activeInstrument.scienceUnlockCost === 0 ? 'Free Starter' : `${activeInstrument.scienceUnlockCost} Sci`}
              </div>
              <div className="text-xs text-slate-400 mt-0.5">{activeInstrument.tileName}</div>
            </div>

            <div>
              <div className="text-xs text-slate-400">Part Mass & Cost</div>
              <div className="mt-1 text-lg font-mono tabular-nums font-semibold text-white">
                {activeInstrument.mass_t.toFixed(2)} t{' '}
                <span className="text-slate-500">·</span>{' '}
                <span className="text-emerald-400">
                  {activeInstrument.cost_k === 0 ? '$0 (Free)' : `$${(activeInstrument.cost_k * 1000).toLocaleString()}`}
                </span>
              </div>
              <div className="text-xs text-slate-400 mt-0.5">Launch & recovery valued</div>
            </div>

            <div>
              <div className="text-xs text-slate-400">Blueprint Graph Check</div>
              <div className="mt-1 text-lg font-mono tabular-nums font-semibold text-emerald-400">
                {connectivity?.isConnected ? '1 Connected Graph' : 'Graph Warning'}
              </div>
              <div className="text-xs font-mono tabular-nums text-slate-400 mt-0.5">
                {connectivity
                  ? `${connectivity.partCount} sub-parts · ${connectivity.jointCount} joints`
                  : 'No blueprint data'}
              </div>
            </div>
          </div>

          {/* Blueprint Schematic + Sub-Part Manifest */}
          <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
            <section className="lg:col-span-5 border border-slate-800 bg-[#0E131D] rounded-md p-4 flex flex-col gap-3">
              <div className="flex items-center justify-between gap-2">
                <div>
                  <h3 className="text-sm font-semibold text-white">Blueprint Schematic</h3>
                  <p className="text-xs font-mono text-slate-400">
                    Blueprints/{activeInstrument.blueprintFile}
                  </p>
                </div>
                <label className="flex items-center gap-2 text-xs text-slate-300 cursor-pointer select-none">
                  <input
                    type="checkbox"
                    checked={showJoints}
                    onChange={(e) => setShowJoints(e.target.checked)}
                    className="accent-cyan-500"
                  />
                  Joint overlay
                </label>
              </div>

              <BlueprintSchematic blueprint={activeBlueprint} showJoints={showJoints} />

              {activeBlueprint && (
                <div className="flex items-center justify-between text-xs font-mono tabular-nums text-slate-400">
                  <span>
                    Envelope: {activeBlueprint.bounds.width.toFixed(2)}m ×{' '}
                    {activeBlueprint.bounds.height.toFixed(2)}m
                  </span>
                  <span>Anchor: BottomCenter · Overlap clipping allowed</span>
                </div>
              )}
            </section>

            <section className="lg:col-span-7 border border-slate-800 bg-[#0E131D] rounded-md p-4 flex flex-col">
              <div className="flex items-baseline justify-between gap-2 mb-3">
                <h3 className="text-sm font-semibold text-white">
                  Connected Sub-Part Assembly ({activeBlueprint?.parts.length ?? 0})
                </h3>
                <span className="text-xs text-slate-400">
                  SFS 1.7 parts stripped to composite mesh + colliders at load
                </span>
              </div>

              <div className="flex-1 overflow-auto border border-slate-800 rounded bg-[#07090E]">
                <table className="w-full text-left border-collapse">
                  <thead className="border-b border-slate-800 bg-[#0B1018] text-xs text-slate-400">
                    <tr>
                      <th className="py-2 px-3 font-medium">#</th>
                      <th className="py-2 px-3 font-medium">SFS 1.7 Part</th>
                      <th className="py-2 px-3 font-medium text-right">Size (m)</th>
                      <th className="py-2 px-3 font-medium text-right">Rot</th>
                      <th className="py-2 px-3 font-medium">Finish</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-800/70 text-xs">
                    {(activeBlueprint?.parts ?? []).map((p) => (
                      <tr key={p.index} className="hover:bg-slate-800/30">
                        <td className="py-2 px-3 font-mono tabular-nums text-slate-500">
                          {p.index}
                        </td>
                        <td className="py-2 px-3 font-medium text-slate-200">{p.partName}</td>
                        <td className="py-2 px-3 font-mono tabular-nums text-right text-slate-300">
                          {p.width.toFixed(2)} × {p.height.toFixed(2)}
                        </td>
                        <td className="py-2 px-3 font-mono tabular-nums text-right text-slate-400">
                          {p.rotationDeg.toFixed(0)}°
                        </td>
                        <td className="py-2 px-3 font-mono text-slate-400">{p.colorTex}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          </div>

          {/* Science Multiplier Calculator */}
          <section className="border border-slate-800 bg-[#0E131D] rounded-md p-4 space-y-4">
            <div className="flex flex-wrap items-center justify-between gap-4">
              <div>
                <h3 className="text-sm font-semibold text-white">
                  Science Yield Comparison — {activeBody}
                </h3>
                <p className="text-xs text-slate-400 mt-0.5">
                  Each instrument records its own independent experiment pool per body and zone,
                  banked on safe Earth recovery.
                </p>
              </div>

              <div className="flex items-center gap-2">
                <label
                  htmlFor="science-body-select"
                  className="text-xs font-medium text-slate-400 whitespace-nowrap"
                >
                  Target Body
                </label>
                <select
                  id="science-body-select"
                  value={activeBody}
                  onChange={(e) => setSelectedBody(e.target.value)}
                  className="bg-[#07090E] border border-slate-700 rounded-md px-3 py-1.5 text-sm text-white focus:outline-none focus:border-cyan-500"
                >
                  {bodyNames.map((b) => (
                    <option key={b} value={b}>
                      {b}
                    </option>
                  ))}
                </select>
              </div>
            </div>

            <div className="overflow-x-auto border border-slate-800 rounded bg-[#07090E]">
              <table className="w-full text-left border-collapse">
                <thead className="border-b border-slate-800 bg-[#0B1018] text-xs text-slate-400">
                  <tr>
                    <th className="py-2.5 px-4 font-medium">Flight Situation</th>
                    <th className="py-2.5 px-4 font-medium text-right">Multiplier</th>
                    <th className="py-2.5 px-4 font-medium text-right">Capsule Baseline</th>
                    <th className="py-2.5 px-4 font-medium text-right">
                      {activeInstrument.shortLabel} 1st Survey
                    </th>
                    <th className="py-2.5 px-4 font-medium text-right">Net Gain</th>
                    <th className="py-2.5 px-4 font-medium text-right">
                      Full Survey (w/ Repeats)
                    </th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/70 text-xs">
                  {situationRows.map((row) => (
                    <tr key={row.key} className="hover:bg-slate-800/30">
                      <td className="py-2.5 px-4 font-medium text-slate-200">
                        {row.label}
                        {row.boosted.isSpecialty && (
                          <span className="ml-2 font-mono text-cyan-400">· Specialty</span>
                        )}
                      </td>
                      <td
                        className={`py-2.5 px-4 font-mono tabular-nums text-right font-semibold ${
                          row.boosted.isSpecialty ? 'text-cyan-400' : 'text-slate-300'
                        }`}
                      >
                        {row.boosted.multiplier.toFixed(2)}x
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-right text-slate-400">
                        +{row.baseline.firstSurvey} Sci
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-right font-semibold text-white">
                        +{row.boosted.firstSurvey} Sci
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-right text-emerald-400">
                        +{row.deltaFirst} Sci
                      </td>
                      <td className="py-2.5 px-4 font-mono tabular-nums text-right text-amber-300">
                        +{row.boosted.totalMax} Sci
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      </div>
    </div>
  );
}
