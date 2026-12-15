import { Save } from 'lucide-react';
import type { EconomyConfig, TechTreeFile } from '../types';

interface EconomyViewProps {
  tree: TechTreeFile;
  sciencePlan: string;
  onUpdateTree: (next: TechTreeFile) => Promise<void>;
  saving: boolean;
}

const SITUATIONS = [
  ['landed', 'Landed'],
  ['lower_atmo', 'Lower Atmo'],
  ['upper_atmo', 'Upper Atmo'],
  ['suborbital', 'Suborbital'],
  ['flyby', 'Flyby'],
  ['low_orbit', 'Low Orbit'],
  ['high_orbit', 'High Orbit'],
] as const;

export function EconomyView({ tree, sciencePlan, onUpdateTree, saving }: EconomyViewProps) {
  const econ: EconomyConfig = tree.economy ?? {
    difficulty: 'Realistic',
    starting_funds_k: 200,
    repeat_fraction: 0.4,
    max_repeats: 4,
    recovery_refund: { at_space_center: 0.9, elsewhere_on_earth: 0.65, other_body: 0 },
    bodies: {},
  };

  const refund = econ.recovery_refund ?? { at_space_center: 0.9, elsewhere_on_earth: 0.65, other_body: 0 };
  const bodies = econ.bodies ?? {};

  const updateEconomy = (patch: Partial<EconomyConfig>) => {
    onUpdateTree({
      ...tree,
      economy: { ...econ, ...patch },
    });
  };

  const updateRefund = (key: 'at_space_center' | 'elsewhere_on_earth' | 'other_body', pct: string) => {
    const val = Math.min(100, Math.max(0, Number(pct) || 0)) / 100;
    updateEconomy({
      recovery_refund: { ...refund, [key]: Number(val.toFixed(2)) },
    });
  };

  const updateBodySci = (body: string, sit: string, raw: string) => {
    const val = Math.max(0, Number(raw) || 0);
    const curBody = bodies[body] ?? {};
    const curSci = curBody.sci ?? {};
    updateEconomy({
      bodies: {
        ...bodies,
        [body]: {
          ...curBody,
          sci: { ...curSci, [sit]: val },
        },
      },
    });
  };

  const totalParts = tree.elements.reduce((acc, el) => acc + (el.parts?.length ?? 0), 0);
  const pricedParts = tree.elements.reduce(
    (acc, el) => acc + (el.parts?.filter((p) => (p.cost_k ?? 0) > 0).length ?? 0),
    0
  );
  const totalSciRequired = tree.elements.reduce((acc, el) => acc + (el.science_cost ?? 0), 0);

  return (
    <div className="flex-1 min-h-0 overflow-y-auto bg-[#07090E]">
      <div className="max-w-6xl mx-auto p-6 space-y-6">
        <div className="flex flex-wrap items-center justify-between gap-4 border-b border-slate-800 pb-4">
          <div>
            <h1 className="text-lg font-semibold text-white">Career Economy & Science Tuning</h1>
            <p className="mt-1 text-sm text-slate-400">
              Adjust starting funds, Earth recovery refund percentages, and per-body experiment science yields. Changes save directly into{' '}
              <span className="font-mono text-slate-300">career_tech_tree.json</span>.
            </p>
          </div>
          <button
            type="button"
            disabled={saving}
            onClick={() => onUpdateTree(tree)}
            className="flex items-center gap-2 px-4 py-2 text-xs font-semibold bg-cyan-600 hover:bg-cyan-500 disabled:opacity-50 text-white rounded-md transition-colors"
          >
            <Save className="w-3.5 h-3.5" />
            {saving ? 'Saving...' : 'Save Economy JSON'}
          </button>
        </div>

        {/* Summary Metrics */}
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-4">
          <div className="p-4 rounded-md bg-[#0E131D] border border-slate-800">
            <div className="text-xs text-slate-400">Starting Funds</div>
            <div className="mt-1 text-xl font-bold font-mono tabular-nums text-emerald-400">
              ${Math.round((econ.starting_funds_k ?? 100) * 1000).toLocaleString()}
            </div>
          </div>
          <div className="p-4 rounded-md bg-[#0E131D] border border-slate-800">
            <div className="text-xs text-slate-400">Space Center Recovery</div>
            <div className="mt-1 text-xl font-bold font-mono tabular-nums text-cyan-400">
              {Math.round((refund.at_space_center ?? 0.9) * 100)}%
            </div>
          </div>
          <div className="p-4 rounded-md bg-[#0E131D] border border-slate-800">
            <div className="text-xs text-slate-400">Priced Parts</div>
            <div className="mt-1 text-xl font-bold font-mono tabular-nums text-white">
              {pricedParts} / {totalParts}
            </div>
          </div>
          <div className="p-4 rounded-md bg-[#0E131D] border border-slate-800">
            <div className="text-xs text-slate-400">Total Tech Tree Science</div>
            <div className="mt-1 text-xl font-bold font-mono tabular-nums text-amber-400">
              {totalSciRequired.toLocaleString()} Sci
            </div>
          </div>
        </div>

        {/* Core Funds & Recovery Sliders */}
        <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
          <section className="p-5 rounded-md bg-[#0E131D] border border-slate-800 space-y-4">
            <h2 className="text-sm font-semibold text-white">Funds & Recovery Refunds</h2>
            <div className="grid grid-cols-2 gap-4">
              <div>
                <label className="block text-xs text-slate-400 mb-1.5">Starting Funds ($k)</label>
                <input
                  type="number"
                  min={0}
                  step={5}
                  value={econ.starting_funds_k ?? 100}
                  onChange={(e) => updateEconomy({ starting_funds_k: Number(e.target.value) || 0 })}
                  className="w-full bg-[#07090E] border border-slate-700 rounded px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
                />
              </div>
              <div>
                <label className="block text-xs text-slate-400 mb-1.5">Space Center Refund (%)</label>
                <input
                  type="number"
                  min={0}
                  max={100}
                  value={Math.round((refund.at_space_center ?? 0.9) * 100)}
                  onChange={(e) => updateRefund('at_space_center', e.target.value)}
                  className="w-full bg-[#07090E] border border-slate-700 rounded px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
                />
              </div>
              <div>
                <label className="block text-xs text-slate-400 mb-1.5">Elsewhere on Earth (%)</label>
                <input
                  type="number"
                  min={0}
                  max={100}
                  value={Math.round((refund.elsewhere_on_earth ?? 0.65) * 100)}
                  onChange={(e) => updateRefund('elsewhere_on_earth', e.target.value)}
                  className="w-full bg-[#07090E] border border-slate-700 rounded px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
                />
              </div>
              <div>
                <label className="block text-xs text-slate-400 mb-1.5">Repeat Telemetry Scale (%)</label>
                <input
                  type="number"
                  min={0}
                  max={100}
                  value={Math.round((econ.repeat_fraction ?? 0.4) * 100)}
                  onChange={(e) =>
                    updateEconomy({
                      repeat_fraction: Number((Math.max(0, Number(e.target.value) || 0) / 100).toFixed(2)),
                    })
                  }
                  className="w-full bg-[#07090E] border border-slate-700 rounded px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
                />
              </div>
            </div>
            <div>
              <label className="block text-xs text-slate-400 mb-1.5">Max Repeats per Experiment</label>
              <input
                type="number"
                min={0}
                max={10}
                value={econ.max_repeats ?? 4}
                onChange={(e) => updateEconomy({ max_repeats: Math.max(0, Math.round(Number(e.target.value) || 0)) })}
                className="w-36 bg-[#07090E] border border-slate-700 rounded px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
              />
            </div>
          </section>

          <section className="p-5 rounded-md bg-[#0E131D] border border-slate-800 space-y-3">
            <h2 className="text-sm font-semibold text-white">Science Return Mechanics</h2>
            <ul className="text-xs text-slate-300 space-y-2 leading-relaxed">
              <li>
                <span className="text-cyan-400 font-semibold">Recovery-Only:</span> Conducting experiments writes pending records onto the vessel&apos;s Capsule or Probe; Science is only credited when recovered on Earth.
              </li>
              <li>
                <span className="text-cyan-400 font-semibold">Quicksave & Revert Safe:</span> Pending records save inside part <span className="font-mono">stringVariables</span> and banked totals save inside <span className="font-mono">CareerState.unlocked_Upgrades</span>, so quickloads and reverts stay synced.
              </li>
              <li>
                <span className="text-cyan-400 font-semibold">First-Time vs. Repeatable:</span> First return pays 100% of the body&apos;s base yield; repeat telemetry flights pay diminishing returns ({Math.round((econ.repeat_fraction ?? 0.4) * 100)}% / run) up to {econ.max_repeats ?? 4} times.
              </li>
            </ul>
          </section>
        </div>

        {/* Per-Body Science Matrix */}
        <section className="rounded-md bg-[#0E131D] border border-slate-800 overflow-hidden">
          <div className="px-5 py-3.5 border-b border-slate-800 flex items-center justify-between">
            <h2 className="text-sm font-semibold text-white">Base Science Yield by Body & Situation</h2>
            <span className="text-xs text-slate-400">First-time Earth recovery value (Sci)</span>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead>
                <tr className="border-b border-slate-800 text-slate-400 bg-[#0A0F17]">
                  <th className="py-2.5 px-4 font-medium">Body</th>
                  {SITUATIONS.map(([k, label]) => (
                    <th key={k} className="py-2.5 px-3 font-medium">
                      {label}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-800/70">
                {Object.entries(bodies).map(([bodyName, cfg]) => (
                  <tr key={bodyName} className="hover:bg-slate-900/40">
                    <td className="py-2.5 px-4 font-semibold text-slate-100">{bodyName}</td>
                    {SITUATIONS.map(([sitKey]) => {
                      const val = cfg?.sci?.[sitKey];
                      return (
                        <td key={sitKey} className="py-2 px-3">
                          <input
                            type="number"
                            min={0}
                            placeholder="-"
                            value={val ?? ''}
                            onChange={(e) => updateBodySci(bodyName, sitKey, e.target.value)}
                            className="w-20 bg-[#07090E] border border-slate-700/80 rounded px-2 py-1 text-xs font-mono tabular-nums text-slate-100 focus:outline-none focus:border-cyan-500"
                          />
                        </td>
                      );
                    })}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        {sciencePlan && (
          <section className="rounded-md bg-[#0E131D] border border-slate-800 p-5">
            <h2 className="text-sm font-semibold text-white mb-3">Design Spec (docs/SCIENCE_PLAN.md)</h2>
            <pre className="text-xs font-mono text-slate-300 whitespace-pre-wrap leading-relaxed overflow-x-auto">
              {sciencePlan}
            </pre>
          </section>
        )}
      </div>
    </div>
  );
}
