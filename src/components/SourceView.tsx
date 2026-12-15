import { useMemo, useState } from 'react';
import { Check, Copy, Download } from 'lucide-react';
import type { ModFile } from '../types';

interface SourceViewProps {
  files: ModFile[];
}

export function SourceView({ files }: SourceViewProps) {
  const [selectedPath, setSelectedPath] = useState<string>(() => {
    const preferred = files.find((f) => f.path.endsWith('WorldCreationPatches.cs'));
    return preferred?.path ?? files[0]?.path ?? '';
  });
  const [copied, setCopied] = useState(false);

  const selectedFile = useMemo(
    () => files.find((f) => f.path === selectedPath) ?? files[0],
    [files, selectedPath]
  );

  const handleCopy = async () => {
    if (!selectedFile) return;
    await navigator.clipboard.writeText(selectedFile.content);
    setCopied(true);
    setTimeout(() => setCopied(false), 1600);
  };

  return (
    <div className="flex-1 min-h-0 flex flex-col lg:flex-row">
      {/* File Tree */}
      <aside className="w-full lg:w-[320px] shrink-0 bg-[#0E131D] border-b lg:border-b-0 lg:border-r border-slate-800 flex flex-col min-h-0">
        <div className="p-4 border-b border-slate-800 flex items-center justify-between gap-2">
          <div>
            <h2 className="text-sm font-semibold text-white">Rider Project Files</h2>
            <p className="text-xs text-slate-400 mt-0.5">
              {files.length} files · Extract over existing CareerMode folder
            </p>
          </div>
          <a
            href="/api/download/zip"
            className="p-2 bg-cyan-600 hover:bg-cyan-500 text-white rounded-md transition-colors shrink-0"
            title="Download CareerMode_Updated.zip"
          >
            <Download className="w-4 h-4" />
          </a>
        </div>

        <div className="flex-1 overflow-y-auto p-2 space-y-0.5">
          {files.map((f) => (
            <button
              key={f.path}
              type="button"
              onClick={() => setSelectedPath(f.path)}
              className={`w-full text-left px-3 py-2 rounded-md text-xs font-mono transition-colors truncate ${
                selectedFile?.path === f.path
                  ? 'bg-slate-800 text-cyan-300'
                  : 'text-slate-300 hover:bg-slate-800/50 hover:text-white'
              }`}
            >
              {f.path}
            </button>
          ))}
        </div>
      </aside>

      {/* Code Viewer */}
      <div className="flex-1 min-h-0 flex flex-col bg-[#07090E]">
        {selectedFile && (
          <>
            <div className="px-5 py-3 border-b border-slate-800 bg-[#0B1018] flex items-center justify-between gap-4">
              <span className="font-mono text-xs text-slate-200 truncate">
                CareerMode/{selectedFile.path}
              </span>
              <button
                type="button"
                onClick={handleCopy}
                className="flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium bg-[#0E131D] border border-slate-700 hover:border-slate-500 text-slate-200 rounded-md transition-colors whitespace-nowrap shrink-0"
              >
                {copied ? (
                  <>
                    <Check className="w-3.5 h-3.5 text-emerald-400" />
                    Copied
                  </>
                ) : (
                  <>
                    <Copy className="w-3.5 h-3.5" />
                    Copy File
                  </>
                )}
              </button>
            </div>
            <pre className="flex-1 min-h-0 overflow-auto p-5 text-xs font-mono leading-relaxed text-slate-200">
              <code>{selectedFile.content}</code>
            </pre>
          </>
        )}
      </div>
    </div>
  );
}
