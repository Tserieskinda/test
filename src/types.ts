export interface TreePart {
  id: string;
  name: string;
  cost_k: number;
}

export interface TreeElement {
  name_ID: string;
  parent_Name_ID: string;
  anchor: { x: number; y: number };
  kind: string;
  also_requires?: string[];
  parts: TreePart[];
  partId?: string;
  science_cost?: number | null;
  gate?: unknown;
  gate_text?: string[];
}

export interface BodyEconomy {
  sci?: Record<string, number>;
  dv?: Record<string, number>;
  rate_k_per_t?: Record<string, number>;
  system?: string;
}

export interface RecoveryRefundConfig {
  at_space_center: number;
  elsewhere_on_earth: number;
  other_body: number;
}

export interface EconomyConfig {
  difficulty?: string;
  ascent_leo_mps?: number;
  recovery_only?: boolean;
  starting_funds_k?: number;
  repeat_fraction?: number;
  max_repeats?: number;
  recovery_refund?: RecoveryRefundConfig;
  bodies?: Record<string, BodyEconomy>;
  [key: string]: unknown;
}

export interface TechTreeFile {
  format?: string;
  economy?: EconomyConfig | null;
  elements: TreeElement[];
}

export interface CatalogEntry {
  variantId: string;
  partName: string;
  displayName: string;
  cost: number;
}

export interface ModFile {
  path: string;
  content: string;
}

export interface WorkspacePayload {
  tree: TechTreeFile;
  aliases: Record<string, string | string[]>;
  sciencePlan?: string;
  catalog: {
    entries: CatalogEntry[];
  };
  files: ModFile[];
}

export type PartResolutionStatus = 'aliased' | 'exact' | 'composite' | 'optional' | 'ignored' | 'unresolved';

export interface ResolvedPartInfo {
  builderId: string;
  displayName: string;
  tileName: string;
  status: PartResolutionStatus;
  rule: string;
  matchedVariants: string[];
}
