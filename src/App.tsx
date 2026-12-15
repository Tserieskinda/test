import { useEffect, useState } from 'react';
import { Download } from 'lucide-react';
import { AliasesView } from './components/AliasesView';
import { CatalogView } from './components/CatalogView';
import { EconomyView } from './components/EconomyView';
import { SciencePartsView } from './components/SciencePartsView';
import { SourceView } from './components/SourceView';
import { TechTreeCanvas } from './components/TechTreeCanvas';
import type { TechTreeFile, WorkspacePayload } from './types';

type ActiveTab = 'tree' | 'science' | 'economy' | 'parts' | 'source';
type PartMappingSubTab = 'aliases' | 'catalog';

export default function App() {
  const [workspace, setWorkspace] = useState<WorkspacePayload | null>(null);
  const [activeTab, setActiveTab] = useState<ActiveTab>('tree');
  const [partsSubTab, setPartsSubTab] = useState<PartMappingSubTab>('aliases');
  const [focusRequest, setFocusRequest] = useState<{ tileName: string; seq: number } | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [feedback, setFeedback] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const loadWorkspace = async () => {
    try {
      setLoading(true);
      const res = await fetch('/api/workspace');
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data: WorkspacePayload = await res.json();
      setWorkspace(data);
    } catch (err) {
      setFeedback({
        kind: 'err',
        text: err instanceof Error ? err.message : 'Failed to load workspace data.',
      });
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    loadWorkspace();
  }, []);

  const showToast = (kind: 'ok' | 'err', text: string) => {
    setFeedback({ kind, text });
    setTimeout(() => setFeedback(null), 3200);
  };

  const handleSaveTree = async (nextTree: TechTreeFile) => {
    if (!workspace) return;
    setWorkspace({ ...workspace, tree: nextTree });
    try {
      setSaving(true);
      const res = await fetch('/api/tree', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(nextTree),
      });
      if (!res.ok) throw new Error(`Save failed (${res.status})`);
      showToast('ok', 'Saved career_tech_tree.json into Rider project.');
    } catch (err) {
      showToast('err', err instanceof Error ? err.message : 'Failed to save tree.');
    } finally {
      setSaving(false);
    }
  };

  const handleSaveAliases = async (nextAliases: Record<string, string | string[]>) => {
    if (!workspace) return;
    setWorkspace({ ...workspace, aliases: nextAliases });
    try {
      setSaving(true);
      const res = await fetch('/api/aliases', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(nextAliases),
      });
      if (!res.ok) throw new Error(`Save failed (${res.status})`);
      showToast('ok', 'Saved part_aliases.json into Rider project.');
    } catch (err) {
      showToast('err', err instanceof Error ? err.message : 'Failed to save aliases.');
    } finally {
      setSaving(false);
    }
  };

  const handleInspectTile = (tileName: string) => {
    setFocusRequest((prev) => ({ tileName, seq: (prev?.seq ?? 0) + 1 }));
    setActiveTab('tree');
  };

  return (
    <div className="h-screen flex flex-col bg-[#07090E] text-slate-100 overflow-hidden">
      {/* Three-Zone Top Bar */}
      <header className="h-14 shrink-0 px-6 border-b border-slate-800 bg-[#0B1018] flex items-center justify-between gap-8">
        <span className="text-base font-bold tracking-tight text-white whitespace-nowrap shrink-0">
          SFS 1.7 Career Mode
        </span>

        <nav className="flex items-center gap-6 text-sm font-medium">
          {(
            [
              ['tree', 'Tech Tree'],
              ['science', 'Science Parts'],
              ['economy', 'Economy'],
              ['parts', 'Part Mapping'],
              ['source', 'Mod Source'],
            ] as const
          ).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setActiveTab(key)}
              className={`py-1 transition-colors whitespace-nowrap shrink-0 border-b-2 ${
                activeTab === key
                  ? 'text-white border-cyan-400'
                  : 'text-slate-400 border-transparent hover:text-slate-200'
              }`}
            >
              {label}
            </button>
          ))}
        </nav>

        <div className="flex items-center gap-3 shrink-0">
          <a
            href="/api/download/zip"
            className="flex items-center gap-2 px-4 py-2 text-xs font-semibold bg-cyan-600 hover:bg-cyan-500 text-white rounded-md transition-colors whitespace-nowrap shrink-0"
          >
            <Download className="w-3.5 h-3.5" />
            Download Rider ZIP
          </a>
        </div>
      </header>

      {/* Save / Error Banner */}
      {feedback && (
        <div
          className={`px-6 py-2 text-xs font-medium border-b ${
            feedback.kind === 'ok'
              ? 'bg-emerald-950/60 border-emerald-800 text-emerald-200'
              : 'bg-rose-950/60 border-rose-800 text-rose-200'
          }`}
        >
          {feedback.text}
        </div>
      )}

      {/* Workspace Body */}
      {loading || !workspace ? (
        <div className="flex-1 flex items-center justify-center text-sm text-slate-400">
          {loading ? 'Loading CareerMode project and 1.7 part catalog...' : 'Unable to load workspace.'}
        </div>
      ) : (
        <main className="flex-1 min-h-0 flex flex-col">
          {activeTab === 'tree' && (
            <TechTreeCanvas
              tree={workspace.tree}
              aliases={workspace.aliases}
              catalog={workspace.catalog.entries}
              onUpdateTree={handleSaveTree}
              saving={saving}
              focusRequest={focusRequest}
            />
          )}
          {activeTab === 'science' && (
            <SciencePartsView
              tree={workspace.tree}
              files={workspace.files}
              onInspectTile={handleInspectTile}
            />
          )}
          {activeTab === 'economy' && (
            <EconomyView
              tree={workspace.tree}
              sciencePlan={workspace.sciencePlan ?? ''}
              onUpdateTree={handleSaveTree}
              saving={saving}
            />
          )}
          {activeTab === 'parts' && (
            <div className="flex-1 min-h-0 flex flex-col">
              <div className="shrink-0 border-b border-slate-800 bg-[#0B1018]/70 px-6 py-2 flex items-center gap-2">
                <button
                  type="button"
                  onClick={() => setPartsSubTab('aliases')}
                  className={`px-3 py-1.5 text-xs font-medium rounded transition-colors ${
                    partsSubTab === 'aliases'
                      ? 'bg-slate-800 text-white'
                      : 'text-slate-400 hover:text-slate-200'
                  }`}
                >
                  Part Aliases
                </button>
                <button
                  type="button"
                  onClick={() => setPartsSubTab('catalog')}
                  className={`px-3 py-1.5 text-xs font-medium rounded transition-colors ${
                    partsSubTab === 'catalog'
                      ? 'bg-slate-800 text-white'
                      : 'text-slate-400 hover:text-slate-200'
                  }`}
                >
                  SFS 1.7 Catalog
                </button>
              </div>
              {partsSubTab === 'aliases' ? (
                <AliasesView
                  tree={workspace.tree}
                  aliases={workspace.aliases}
                  catalog={workspace.catalog.entries}
                  onSaveAliases={handleSaveAliases}
                  saving={saving}
                />
              ) : (
                <CatalogView
                  tree={workspace.tree}
                  aliases={workspace.aliases}
                  catalog={workspace.catalog}
                />
              )}
            </div>
          )}
          {activeTab === 'source' && <SourceView files={workspace.files} />}
        </main>
      )}
    </div>
  );
}
