import { useMemo, useState } from 'react';
import { Download, Save } from 'lucide-react';
import type { CatalogEntry, PartResolutionStatus, TechTreeFile } from '../types';
import { resolveAllTreeParts } from '../utils/resolveParts';

interface AliasesViewProps {
  tree: TechTreeFile;
  aliases: Record<string, string | string[]>;
  catalog: CatalogEntry[];
  onSaveAliases: (next: Record<string, string | string[]>) => Promise<void>;
  saving: boolean;
}

export function AliasesView({
  tree,
  aliases,
  catalog,
  onSaveAliases,
  saving,
}: AliasesViewProps) {
  const [draft, setDraft] = useState<Record<string, string | string[]>>(aliases);
  const [filter, setFilter] = useState<'all' | PartResolutionStatus>('all');
  const [search, setSearch] = useState('');

  const resolved = useMemo(
    () => resolveAllTreeParts(tree, draft, catalog),
    [tree, draft, catalog]
  );

  const counts = useMemo(() => {
    const c = { all: resolved.length, aliased: 0, exact: 0, composite: 0, optional: 0, ignored: 0, unresolved: 0 };
    for (const r of resolved) c[r.status]++;
    return c;
  }, [resolved]);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return resolved.filter((r) => {
      if (filter !== 'all' && r.status !== filter) return false;
      if (!q) return true;
      return (
        r.builderId.toLowerCase().includes(q) ||
        r.displayName.toLowerCase().includes(q) ||
        r.tileName.toLowerCase().includes(q) ||
        r.rule.toLowerCase().includes(q)
      );
    });
  }, [resolved, filter, search]);

  const handleAliasEdit = (builderId: string, rawText: string) => {
    const items = rawText
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean);
    setDraft((prev) => {
      const next = { ...prev };
      if (items.length === 0) {
        delete next[builderId];
      } else {
        next[builderId] = items;
      }
      return next;
    });
  };

  return (
    <div className="flex-1 min-h-0 flex flex-col p-6 max-w-[1440px] w-full mx-auto gap-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-xl font-semibold text-white">
            Part Variant Alias Mapping
          </h1>
          <p className="mt-1 text-sm text-slate-400">
            Maps builder part IDs to SFS 1.7 variants in{' '}
            <span className="font-mono text-slate-300">part_aliases.json</span>.
          </p>
        </div>

        <div className="flex items-center gap-3">
          <a
            href="/api/download/aliases"
            className="flex items-center gap-1.5 px-3 py-2 text-xs font-medium bg-[#0E131D] border border-slate-700 hover:border-slate-500 text-slate-200 rounded-md transition-colors whitespace-nowrap"
          >
            <Download className="w-3.5 h-3.5" />
            part_aliases.json
          </a>
          <button
            type="button"
            disabled={saving}
            onClick={() => onSaveAliases(draft)}
            className="flex items-center gap-1.5 px-4 py-2 text-xs font-medium bg-cyan-600 hover:bg-cyan-500 disabled:opacity-50 text-white rounded-md transition-colors whitespace-nowrap"
          >
            <Save className="w-3.5 h-3.5" />
            {saving ? 'Saving...' : 'Save Aliases'}
          </button>
        </div>
      </div>

      {/* Filter & Search Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-3 bg-[#0E131D] border border-slate-800 rounded-md p-3">
        <div className="flex items-center gap-1 bg-[#07090E] p-1 rounded-md">
          {(
            [
              ['all', `All (${counts.all})`],
              ['aliased', `Aliased (${counts.aliased})`],
              ['exact', `Exact (${counts.exact})`],
              ['composite', `Composite (${counts.composite})`],
              ['optional', `Mod Optional (${counts.optional})`],
              ['ignored', `Ignored (${counts.ignored})`],
              ['unresolved', `Unresolved (${counts.unresolved})`],
            ] as const
          ).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setFilter(key)}
              className={`px-3 py-1.5 text-xs font-medium rounded transition-colors whitespace-nowrap ${
                filter === key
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
          placeholder="Filter builder ID, tile, or variant..."
          className="w-72 bg-[#07090E] border border-slate-700 rounded-md px-3 py-1.5 text-sm text-slate-100 placeholder:text-slate-500 focus:outline-none focus:border-cyan-500"
        />
      </div>

      {/* Aliases Table */}
      <div className="flex-1 min-h-0 overflow-auto border border-slate-800 rounded-md bg-[#0E131D]">
        <table className="w-full text-left border-collapse">
          <thead className="sticky top-0 bg-[#0B1018] border-b border-slate-800 text-xs text-slate-400">
            <tr>
              <th className="py-3 px-4 font-medium">Builder ID</th>
              <th className="py-3 px-4 font-medium">Tile</th>
              <th className="py-3 px-4 font-medium">Status</th>
              <th className="py-3 px-4 font-medium">Alias Rule (comma-separated Variant IDs)</th>
              <th className="py-3 px-4 font-medium">Matched 1.7 Variants</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/70 text-sm">
            {filtered.map((row) => {
              const rawVal = draft[row.builderId];
              const textVal = Array.isArray(rawVal)
                ? rawVal.join(', ')
                : typeof rawVal === 'string'
                  ? rawVal
                  : '';

              return (
                <tr key={`${row.tileName}-${row.builderId}`} className="hover:bg-slate-800/30">
                  <td className="py-2.5 px-4">
                    <div className="font-mono text-xs text-white">{row.builderId}</div>
                    <div className="text-xs text-slate-400">{row.displayName}</div>
                  </td>
                  <td className="py-2.5 px-4 text-xs text-slate-300 whitespace-nowrap">
                    {row.tileName}
                  </td>
                  <td className="py-2.5 px-4 text-xs font-mono whitespace-nowrap">
                    {row.status === 'aliased' && (
                      <span className="text-cyan-400">● Aliased</span>
                    )}
                    {row.status === 'exact' && (
                      <span className="text-emerald-400">● Exact</span>
                    )}
                    {row.status === 'composite' && (
                      <span className="text-sky-300">● Composite BP</span>
                    )}
                    {row.status === 'optional' && (
                      <span className="text-violet-300">● Mod Optional</span>
                    )}
                    {row.status === 'ignored' && (
                      <span className="text-amber-400">▲ Ignored</span>
                    )}
                    {row.status === 'unresolved' && (
                      <span className="text-rose-400">✖ Unresolved</span>
                    )}
                  </td>
                  <td className="py-2.5 px-4">
                    <input
                      type="text"
                      value={textVal}
                      onChange={(e) => handleAliasEdit(row.builderId, e.target.value)}
                      disabled={row.status === 'composite'}
                      placeholder={
                        row.status === 'composite'
                          ? '(registered at runtime via CompositePartsAPI)'
                          : row.status === 'exact'
                            ? '(uses exact part.name match)'
                            : 'Variant ID...'
                      }
                      className="w-full min-w-[260px] bg-[#07090E] border border-slate-700 rounded px-2.5 py-1 text-xs font-mono text-slate-100 placeholder:text-slate-600 focus:outline-none focus:border-cyan-500 disabled:opacity-60"
                    />
                  </td>
                  <td className="py-2.5 px-4 text-xs font-mono text-slate-400 max-w-[300px] truncate">
                    {row.matchedVariants.length > 0
                      ? row.matchedVariants.join(', ')
                      : row.status === 'optional'
                        ? 'Loaded if SFSAstronautMod active'
                        : row.status === 'ignored'
                          ? 'Skipped cleanly'
                          : '—'}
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
