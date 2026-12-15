import { useMemo, useState } from 'react';
import type { CatalogEntry, TechTreeFile } from '../types';
import { resolveAllTreeParts } from '../utils/resolveParts';

interface CatalogViewProps {
  tree: TechTreeFile;
  aliases: Record<string, string | string[]>;
  catalog: {
    entries: CatalogEntry[];
  };
}

export function CatalogView({ tree, aliases, catalog }: CatalogViewProps) {
  const [search, setSearch] = useState('');
  const [onlyAssigned, setOnlyAssigned] = useState<'all' | 'assigned' | 'unassigned'>('all');

  const variantAssignments = useMemo(() => {
    const map = new Map<string, string[]>();
    const resolved = resolveAllTreeParts(tree, aliases, catalog.entries);
    for (const r of resolved) {
      for (const vid of r.matchedVariants) {
        const list = map.get(vid) ?? [];
        if (!list.includes(r.tileName)) list.push(r.tileName);
        map.set(vid, list);
      }
    }
    return map;
  }, [tree, aliases, catalog.entries]);

  const rows = useMemo(() => {
    const q = search.trim().toLowerCase();
    return catalog.entries.filter((entry) => {
      const assigned = variantAssignments.has(entry.variantId);
      if (onlyAssigned === 'assigned' && !assigned) return false;
      if (onlyAssigned === 'unassigned' && assigned) return false;
      if (!q) return true;
      return (
        entry.variantId.toLowerCase().includes(q) ||
        entry.partName.toLowerCase().includes(q) ||
        entry.displayName.toLowerCase().includes(q)
      );
    });
  }, [catalog.entries, variantAssignments, search, onlyAssigned]);

  return (
    <div className="flex-1 min-h-0 flex flex-col p-6 max-w-[1440px] w-full mx-auto gap-5">
      <div className="flex flex-wrap items-baseline justify-between gap-4">
        <div>
          <h1 className="text-xl font-semibold text-white">SFS 1.7 Part Catalog</h1>
          <p className="mt-1 text-sm text-slate-400">
            <span className="font-mono tabular-nums text-slate-200">
              {catalog.entries.length}
            </span>{' '}
            part variants loaded from SFS 1.7
          </p>
        </div>
      </div>

      <div className="flex flex-wrap items-center justify-between gap-3 bg-[#0E131D] border border-slate-800 rounded-md p-3">
        <div className="flex items-center gap-1 bg-[#07090E] p-1 rounded-md">
          {(
            [
              ['all', 'All Variants'],
              ['assigned', 'Assigned to Tree'],
              ['unassigned', 'Not in Tree'],
            ] as const
          ).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setOnlyAssigned(key)}
              className={`px-3 py-1.5 text-xs font-medium rounded transition-colors whitespace-nowrap ${
                onlyAssigned === key
                  ? 'bg-slate-800 text-white'
                  : 'text-slate-400 hover:text-slate-200'
              }`}
            >
              {label}
            </button>
          ))}
        </div>

        <input
          type="text"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          placeholder="Search variant ID, part name, or display name..."
          className="w-72 bg-[#07090E] border border-slate-700 rounded-md px-3 py-1.5 text-sm text-slate-100 placeholder:text-slate-500 focus:outline-none focus:border-cyan-500"
        />
      </div>

      <div className="flex-1 min-h-0 overflow-auto border border-slate-800 rounded-md bg-[#0E131D]">
        <table className="w-full text-left border-collapse">
          <thead className="sticky top-0 bg-[#0B1018] border-b border-slate-800 text-xs text-slate-400">
            <tr>
              <th className="py-3 px-4 font-medium">Variant Name ID</th>
              <th className="py-3 px-4 font-medium">Part Name</th>
              <th className="py-3 px-4 font-medium">Display Name</th>
              <th className="py-3 px-4 font-medium text-right">Vanilla Cost</th>
              <th className="py-3 px-4 font-medium">Assigned Tech Tree Tiles</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/70 text-sm">
            {rows.map((entry) => {
              const tiles = variantAssignments.get(entry.variantId) ?? [];
              return (
                <tr key={entry.variantId} className="hover:bg-slate-800/30">
                  <td className="py-2.5 px-4 font-mono text-xs text-white">
                    {entry.variantId}
                  </td>
                  <td className="py-2.5 px-4 font-mono text-xs text-slate-300">
                    {entry.partName}
                  </td>
                  <td className="py-2.5 px-4 text-xs text-slate-300">
                    {entry.displayName || '—'}
                  </td>
                  <td className="py-2.5 px-4 text-xs font-mono tabular-nums text-right text-slate-400">
                    {entry.cost}
                  </td>
                  <td className="py-2.5 px-4 text-xs text-slate-300">
                    {tiles.length > 0 ? (
                      <span className="text-cyan-300">{tiles.join(', ')}</span>
                    ) : (
                      <span className="text-slate-500">Unassigned</span>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </div>
  );
}
