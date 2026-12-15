import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Crosshair, Minus, Plus, RotateCcw, Save } from 'lucide-react';
import type { CatalogEntry, TechTreeFile, TreeElement } from '../types';
import { INSTRUMENT_BY_ID } from '../utils/compositeParts';
import { resolvePart } from '../utils/resolveParts';

interface TechTreeCanvasProps {
  tree: TechTreeFile;
  aliases: Record<string, string | string[]>;
  catalog: CatalogEntry[];
  onUpdateTree: (next: TechTreeFile) => Promise<void>;
  saving: boolean;
  focusRequest?: { tileName: string; seq: number } | null;
}

const NODE_W = 196;
const NODE_H = 54;
const FLOW_SCALE_X = 1.9;
const FLOW_SCALE_Y = 0.52;

export function TechTreeCanvas({
  tree,
  aliases,
  catalog,
  onUpdateTree,
  saving,
  focusRequest,
}: TechTreeCanvasProps) {
  const tiles = useMemo(
    () => tree.elements.filter((el) => el.kind === 'tile'),
    [tree.elements]
  );

  const [selectedId, setSelectedId] = useState<string>(() => focusRequest?.tileName || tiles[0]?.name_ID || '');
  const [search, setSearch] = useState('');
  const [zoom, setZoom] = useState(0.68);
  const [pan, setPan] = useState({ x: 140, y: 185 });
  const [cursorCoords, setCursorCoords] = useState({ x: 0, y: 0 });
  const draggingRef = useRef(false);
  const movedRef = useRef(false);
  const lastMouseRef = useRef({ x: 0, y: 0 });
  const containerRef = useRef<HTMLDivElement>(null);

  const positions = useMemo(() => {
    const map = new Map<string, { x: number; y: number }>();
    const root =
      tiles.find((t) => !t.parent_Name_ID) ?? tiles[0];
    const rx = root?.anchor?.x ?? 0;
    const ry = root?.anchor?.y ?? 0;

    for (const t of tiles) {
      // Left-to-right flowchart: progression tier advances rightward (+X), branches fan downward (+Y in DOM)
      const dx = (ry - (t.anchor?.y ?? ry)) * FLOW_SCALE_X;
      const dy = ((t.anchor?.x ?? rx) - rx) * FLOW_SCALE_Y;
      map.set(t.name_ID, { x: dx, y: dy });
    }
    return map;
  }, [tiles]);

  useEffect(() => {
    if (!focusRequest?.tileName) return;
    setSelectedId(focusRequest.tileName);
    const pos = positions.get(focusRequest.tileName);
    if (!pos) return;
    const rect = containerRef.current?.getBoundingClientRect();
    const targetZoom = 0.78;
    const viewW = rect?.width ?? 980;
    const viewH = rect?.height ?? 760;
    setZoom(targetZoom);
    setPan({
      x: viewW * 0.48 - pos.x * targetZoom,
      y: viewH * 0.36 - pos.y * targetZoom,
    });
  }, [focusRequest, positions]);

  const selectedTile: TreeElement | undefined = useMemo(
    () => tiles.find((t) => t.name_ID === selectedId) ?? tiles[0],
    [tiles, selectedId]
  );

  const resolvedParts = useMemo(() => {
    if (!selectedTile) return [];
    return (selectedTile.parts ?? []).map((p) =>
      resolvePart(p.id, p.name || p.id, selectedTile.name_ID, aliases, catalog)
    );
  }, [selectedTile, aliases, catalog]);

  const matchingIds = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return new Set<string>();
    const set = new Set<string>();
    for (const t of tiles) {
      if (
        t.name_ID.toLowerCase().includes(q) ||
        t.parts?.some(
          (p) => p.id.toLowerCase().includes(q) || p.name?.toLowerCase().includes(q)
        )
      ) {
        set.add(t.name_ID);
      }
    }
    return set;
  }, [tiles, search]);

  const handleResetView = () => {
    const rect = containerRef.current?.getBoundingClientRect();
    setZoom(0.68);
    setPan({
      x: rect ? Math.max(120, rect.width * 0.14) : 140,
      y: rect ? Math.max(175, rect.height * 0.24) : 185,
    });
  };

  const handleWheel = (e: React.WheelEvent) => {
    e.preventDefault();
    const factor = e.deltaY < 0 ? 1.1 : 0.91;
    const nextZoom = Math.min(1.6, Math.max(0.28, zoom * factor));
    const rect = containerRef.current?.getBoundingClientRect();
    if (rect) {
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      const ratio = nextZoom / zoom;
      setPan({
        x: mx - (mx - pan.x) * ratio,
        y: my - (my - pan.y) * ratio,
      });
    }
    setZoom(nextZoom);
  };

  const handlePointerDown = (e: React.PointerEvent) => {
    if (e.button !== 0 && e.button !== 1) return;
    draggingRef.current = true;
    movedRef.current = false;
    lastMouseRef.current = { x: e.clientX, y: e.clientY };
  };

  const handlePointerMove = (e: React.PointerEvent) => {
    const rect = containerRef.current?.getBoundingClientRect();
    if (rect) {
      setCursorCoords({
        x: Math.round((e.clientX - rect.left - pan.x) / zoom),
        y: Math.round((e.clientY - rect.top - pan.y) / zoom),
      });
    }
    if (!draggingRef.current) return;
    const dx = e.clientX - lastMouseRef.current.x;
    const dy = e.clientY - lastMouseRef.current.y;
    if (Math.abs(dx) > 3 || Math.abs(dy) > 3) movedRef.current = true;
    lastMouseRef.current = { x: e.clientX, y: e.clientY };
    setPan((prev) => ({ x: prev.x + dx, y: prev.y + dy }));
  };

  const handlePointerUp = () => {
    draggingRef.current = false;
  };

  const handleScienceChange = (val: string) => {
    if (!selectedTile) return;
    const num = val === '' ? null : Number(val);
    const nextElements = tree.elements.map((el) =>
      el.name_ID === selectedTile.name_ID
        ? { ...el, science_cost: Number.isFinite(num) ? num : null }
        : el
    );
    onUpdateTree({ ...tree, elements: nextElements });
  };

  const handlePartCostChange = (partId: string, val: string) => {
    if (!selectedTile) return;
    const num = Number(val) || 0;
    const nextElements = tree.elements.map((el) => {
      if (el.name_ID !== selectedTile.name_ID) return el;
      return {
        ...el,
        parts: el.parts.map((p) => (p.id === partId ? { ...p, cost_k: num } : p)),
      };
    });
    onUpdateTree({ ...tree, elements: nextElements });
  };

  return (
    <div className="flex flex-1 min-h-0 flex-col lg:flex-row">
      {/* Main Pan & Zoom Viewport */}
      <div className="relative flex-1 min-h-[480px] overflow-hidden bg-[#07090E] border-b lg:border-b-0 lg:border-r border-slate-800">
        {/* Top Overlay Toolbar */}
        <div className="absolute top-4 left-4 right-4 z-20 flex flex-wrap items-center justify-between gap-3 pointer-events-none">
          <div className="flex items-center gap-2 pointer-events-auto bg-[#0E131D]/95 border border-slate-800 rounded-md px-3 py-1.5">
            <input
              type="text"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Search tile or part..."
              className="w-48 bg-transparent text-sm text-slate-100 placeholder:text-slate-500 focus:outline-none"
            />
            {search && (
              <button
                type="button"
                onClick={() => setSearch('')}
                className="text-xs text-slate-400 hover:text-slate-200 whitespace-nowrap"
              >
                Clear
              </button>
            )}
          </div>

          <div className="flex items-center gap-1.5 pointer-events-auto bg-[#0E131D]/95 border border-slate-800 rounded-md p-1">
            <button
              type="button"
              onClick={() => setZoom((z) => Math.max(0.28, z - 0.1))}
              className="p-1.5 text-slate-300 hover:text-white hover:bg-slate-800 rounded transition-colors"
              aria-label="Zoom out"
            >
              <Minus className="w-4 h-4" />
            </button>
            <span className="px-2 text-xs font-mono tabular-nums text-slate-300 w-12 text-center">
              {Math.round(zoom * 100)}%
            </span>
            <button
              type="button"
              onClick={() => setZoom((z) => Math.min(1.6, z + 0.1))}
              className="p-1.5 text-slate-300 hover:text-white hover:bg-slate-800 rounded transition-colors"
              aria-label="Zoom in"
            >
              <Plus className="w-4 h-4" />
            </button>
            <button
              type="button"
              onClick={handleResetView}
              className="flex items-center gap-1.5 px-2.5 py-1.5 text-xs font-medium text-slate-300 hover:text-white hover:bg-slate-800 rounded transition-colors whitespace-nowrap"
            >
              <RotateCcw className="w-3.5 h-3.5" />
              Reset
            </button>
          </div>
        </div>

        {/* Coordinate & Legend Readout */}
        <div className="absolute bottom-4 left-4 z-20 flex items-center gap-4 pointer-events-none bg-[#0E131D]/90 border border-slate-800 rounded-md px-3 py-1.5 text-xs text-slate-400">
          <span className="flex items-center gap-1.5 font-mono tabular-nums">
            <Crosshair className="w-3.5 h-3.5 text-cyan-400" />
            {cursorCoords.x}, {cursorCoords.y}
          </span>
          <span aria-hidden="true">·</span>
          <span className="text-cyan-400">Solid: Parent</span>
          <span aria-hidden="true">·</span>
          <span className="text-amber-400">Dashed: Also Requires</span>
        </div>

        {/* Interactive Canvas */}
        <div
          ref={containerRef}
          onWheel={handleWheel}
          onPointerDown={handlePointerDown}
          onPointerMove={handlePointerMove}
          onPointerUp={handlePointerUp}
          onPointerLeave={handlePointerUp}
          className="w-full h-full cursor-crosshair select-none touch-none"
          style={{
            backgroundImage:
              'radial-gradient(circle, rgba(148,163,184,0.12) 1px, transparent 1px)',
            backgroundSize: `${24 * zoom}px ${24 * zoom}px`,
            backgroundPosition: `${pan.x}px ${pan.y}px`,
          }}
        >
          <div
            style={{
              transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom})`,
              transformOrigin: '0 0',
            }}
            className="relative w-0 h-0"
          >
            {/* SVG Edges (Left-to-Right Orthogonal Flowchart Connectors) */}
            <svg
              className="overflow-visible pointer-events-none"
              width="1"
              height="1"
            >
              {tiles.map((tile) => {
                const childPos = positions.get(tile.name_ID);
                if (!childPos) return null;
                const lines: React.ReactNode[] = [];
                const cx = childPos.x - NODE_W / 2;
                const cy = childPos.y;

                if (tile.parent_Name_ID) {
                  const parentPos = positions.get(tile.parent_Name_ID);
                  if (parentPos) {
                    const px = parentPos.x + NODE_W / 2;
                    const py = parentPos.y;
                    const midX = px + (cx - px) * 0.5;
                    const d = cx > px + 10
                      ? `M ${px} ${py} H ${midX} V ${cy} H ${cx}`
                      : `M ${px} ${py} L ${cx} ${cy}`;
                    const isRelated =
                      selectedTile?.name_ID === tile.name_ID ||
                      selectedTile?.name_ID === tile.parent_Name_ID;
                    lines.push(
                      <path
                        key={`${tile.name_ID}-p`}
                        d={d}
                        fill="none"
                        stroke={isRelated ? '#06B6D4' : '#334155'}
                        strokeWidth={isRelated ? 2.5 : 1.5}
                      />
                    );
                  }
                }

                for (const req of tile.also_requires ?? []) {
                  const reqPos = positions.get(req);
                  if (reqPos) {
                    const rxOut = reqPos.x + NODE_W / 2;
                    const ryOut = reqPos.y;
                    const midX = rxOut + (cx - rxOut) * 0.34;
                    const d = cx > rxOut + 10
                      ? `M ${rxOut} ${ryOut} H ${midX} V ${cy} H ${cx}`
                      : `M ${rxOut} ${ryOut} L ${cx} ${cy}`;
                    const isRelated =
                      selectedTile?.name_ID === tile.name_ID ||
                      selectedTile?.name_ID === req;
                    lines.push(
                      <path
                        key={`${tile.name_ID}-r-${req}`}
                        d={d}
                        fill="none"
                        stroke={isRelated ? '#F59E0B' : '#92400E'}
                        strokeWidth={isRelated ? 2.2 : 1.5}
                        strokeDasharray="6 4"
                      />
                    );
                  }
                }

                return lines;
              })}
            </svg>

            {/* Tile Nodes */}
            {tiles.map((tile) => {
              const pos = positions.get(tile.name_ID);
              if (!pos) return null;
              const isSelected = selectedTile?.name_ID === tile.name_ID;
              const isMatch = matchingIds.has(tile.name_ID);
              const isDimmed = matchingIds.size > 0 && !isMatch && !isSelected;
              const resolvedCount = (tile.parts ?? []).filter((p) => {
                const res = resolvePart(p.id, p.name || p.id, tile.name_ID, aliases, catalog);
                return res.status === 'aliased' || res.status === 'exact' || res.status === 'composite';
              }).length;

              return (
                <button
                  key={tile.name_ID}
                  type="button"
                  onClick={() => {
                    if (!movedRef.current) setSelectedId(tile.name_ID);
                  }}
                  style={{
                    width: NODE_W,
                    height: NODE_H,
                    left: pos.x - NODE_W / 2,
                    top: pos.y - NODE_H / 2,
                  }}
                  className={`absolute text-left px-3 py-2 rounded-md border transition-colors ${
                    isSelected
                      ? 'bg-cyan-950/90 border-cyan-400 text-white z-10'
                      : isMatch
                        ? 'bg-amber-950/80 border-amber-400 text-amber-100'
                        : 'bg-[#0E131D] border-slate-700/80 text-slate-200 hover:border-slate-500'
                  } ${isDimmed ? 'opacity-30' : 'opacity-100'}`}
                >
                  <div className="text-xs font-semibold truncate">{tile.name_ID}</div>
                  <div className="mt-0.5 flex items-center justify-between text-[11px] font-mono tabular-nums text-slate-400">
                    <span>
                      {resolvedCount}/{(tile.parts ?? []).length} parts
                    </span>
                    <span>
                      {tile.science_cost != null ? `${tile.science_cost} sci` : 'Free'}
                    </span>
                  </div>
                </button>
              );
            })}
          </div>
        </div>
      </div>

      {/* Right Inspector Sidebar */}
      <aside className="w-full lg:w-[370px] shrink-0 bg-[#0E131D] flex flex-col min-h-0 overflow-y-auto">
        {selectedTile ? (
          <div className="p-5 space-y-5">
            <div>
              <div className="text-xs text-slate-400">
                {selectedTile.parent_Name_ID
                  ? `Parent: ${selectedTile.parent_Name_ID}`
                  : 'Root Tile (Basics)'}
              </div>
              <h2 className="mt-1 text-lg font-semibold text-white">
                {selectedTile.name_ID}
              </h2>
              {selectedTile.also_requires && selectedTile.also_requires.length > 0 && (
                <div className="mt-1 text-xs text-amber-400">
                  Also requires: {selectedTile.also_requires.join(', ')}
                </div>
              )}
            </div>

            <div className="border-t border-slate-800 pt-4">
              <label className="block text-xs font-medium text-slate-400 mb-1.5">
                Science Cost
              </label>
              <div className="flex items-center gap-2">
                <input
                  type="number"
                  min={0}
                  value={selectedTile.science_cost ?? ''}
                  onChange={(e) => handleScienceChange(e.target.value)}
                  placeholder="0"
                  className="w-full bg-[#07090E] border border-slate-700 rounded-md px-3 py-2 text-sm font-mono tabular-nums text-white focus:outline-none focus:border-cyan-500"
                />
                <button
                  type="button"
                  disabled={saving}
                  onClick={() => onUpdateTree(tree)}
                  className="flex items-center gap-1.5 px-3 py-2 text-xs font-medium bg-cyan-600 hover:bg-cyan-500 disabled:opacity-50 text-white rounded-md transition-colors whitespace-nowrap shrink-0"
                >
                  <Save className="w-3.5 h-3.5" />
                  {saving ? 'Saving' : 'Save'}
                </button>
              </div>
            </div>

            <div className="border-t border-slate-800 pt-4">
              <div className="flex items-center justify-between mb-3">
                <h3 className="text-sm font-semibold text-slate-200">
                  Tile Parts ({resolvedParts.length})
                </h3>
                <a
                  href="/api/download/tree"
                  className="text-xs text-cyan-400 hover:text-cyan-300 underline"
                >
                  Download JSON
                </a>
              </div>

              <div className="space-y-3">
                {resolvedParts.map((rp) => {
                  const treePart = selectedTile.parts.find((p) => p.id === rp.builderId);
                  return (
                    <div
                      key={rp.builderId}
                      className="p-3 rounded-md bg-[#07090E] border border-slate-800 space-y-2"
                    >
                      <div className="flex items-start justify-between gap-2">
                        <div>
                          <div className="text-sm font-medium text-slate-100">
                            {rp.displayName}
                          </div>
                          <div className="text-xs font-mono text-slate-400">
                            {rp.builderId}
                          </div>
                        </div>
                        <span
                          className={`text-xs font-mono whitespace-nowrap ${
                            rp.status === 'composite'
                              ? 'text-cyan-400'
                              : rp.status === 'aliased' || rp.status === 'exact'
                                ? 'text-emerald-400'
                                : rp.status === 'ignored'
                                  ? 'text-amber-400'
                                  : 'text-rose-400'
                          }`}
                        >
                          {rp.status === 'composite'
                            ? '● Composite BP'
                            : rp.status === 'aliased' || rp.status === 'exact'
                              ? '● Resolved'
                              : rp.status === 'ignored'
                                ? '▲ Ignored'
                                : '✖ Unresolved'}
                        </span>
                      </div>

                      <div className="text-xs font-mono text-slate-400 break-all">
                        {rp.matchedVariants.length > 0
                          ? `Variants (${rp.matchedVariants.length}): ${rp.matchedVariants.join(', ')}`
                          : rp.rule}
                      </div>

                      {INSTRUMENT_BY_ID.has(rp.builderId) && (
                        <div className="text-xs text-cyan-300 font-mono">
                          {(() => {
                            const inst = INSTRUMENT_BY_ID.get(rp.builderId)!;
                            return `${inst.mass_t.toFixed(2)}t · ${inst.baseMultiplier.toFixed(2)}x base (${inst.specialtyMultiplier.toFixed(2)}x ${inst.specialtySummary})`;
                          })()}
                        </div>
                      )}

                      {treePart && (
                        <div className="flex items-center justify-between gap-2 pt-1 border-t border-slate-800/80">
                          <span className="text-xs text-slate-400">Launch Cost ($k)</span>
                          <input
                            type="number"
                            min={0}
                            step={0.5}
                            value={treePart.cost_k}
                            onChange={(e) => handlePartCostChange(rp.builderId, e.target.value)}
                            className="w-24 bg-[#0E131D] border border-slate-700 rounded px-2 py-1 text-right text-xs font-mono tabular-nums text-slate-100 focus:outline-none focus:border-cyan-500"
                          />
                        </div>
                      )}
                    </div>
                  );
                })}
              </div>
            </div>
          </div>
        ) : (
          <div className="p-6 text-sm text-slate-400">Select a tile on the tree canvas.</div>
        )}
      </aside>
    </div>
  );
}
