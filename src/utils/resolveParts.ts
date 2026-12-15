import type { CatalogEntry, ResolvedPartInfo, TechTreeFile } from '../types';
import { INSTRUMENT_BY_ID } from './compositeParts';

export function resolvePart(
  builderId: string,
  displayName: string,
  tileName: string,
  aliases: Record<string, string | string[]>,
  catalog: CatalogEntry[]
): ResolvedPartInfo {
  const compositeInst = INSTRUMENT_BY_ID.get(builderId);
  if (compositeInst) {
    return {
      builderId,
      displayName,
      tileName,
      status: 'composite',
      rule: `Composite BP (${compositeInst.blueprintFile} · ${compositeInst.baseMultiplier.toFixed(2)}x/${compositeInst.specialtyMultiplier.toFixed(2)}x)`,
      matchedVariants: [`${compositeInst.runtimePartName}_0_0`],
    };
  }

  const variantMap = new Map<string, CatalogEntry>();
  const byPartName = new Map<string, CatalogEntry[]>();

  for (const item of catalog) {
    variantMap.set(item.variantId, item);
    const list = byPartName.get(item.partName) ?? [];
    list.push(item);
    byPartName.set(item.partName, list);
  }

  const rawAlias = aliases[builderId];
  const aliasList = Array.isArray(rawAlias)
    ? rawAlias
    : typeof rawAlias === 'string' && rawAlias.length > 0
      ? [rawAlias]
      : null;

  if (aliasList) {
    if (aliasList.includes('__ignore')) {
      return {
        builderId,
        displayName,
        tileName,
        status: 'ignored',
        rule: '__ignore (absent in 1.7)',
        matchedVariants: [],
      };
    }

    const isOptional = aliasList.includes('__optional');
    const matched: string[] = [];
    for (const rule of aliasList) {
      if (rule === '__optional') continue;
      if (rule.startsWith('@width:')) {
        const [, partName, widthStr] = rule.split(':');
        const candidates = byPartName.get(partName) ?? [];
        for (const c of candidates) {
          matched.push(c.variantId);
        }
        return {
          builderId,
          displayName,
          tileName,
          status: matched.length > 0 ? 'aliased' : isOptional ? 'optional' : 'unresolved',
          rule: `${rule} (runtime width=${widthStr})`,
          matchedVariants: matched,
        };
      }
      if (variantMap.has(rule)) {
        matched.push(rule);
      } else {
        const byName = byPartName.get(rule);
        if (byName && byName.length > 0) {
          for (const c of byName) {
            if (!matched.includes(c.variantId)) matched.push(c.variantId);
          }
        }
      }
    }

    if (matched.length > 0) {
      return {
        builderId,
        displayName,
        tileName,
        status: 'aliased',
        rule: aliasList.join(', '),
        matchedVariants: matched,
      };
    }

    if (isOptional) {
      return {
        builderId,
        displayName,
        tileName,
        status: 'optional',
        rule: 'Optional mod part (SFSAstronautMod)',
        matchedVariants: [],
      };
    }
  }

  const exactList = byPartName.get(builderId);
  if (exactList && exactList.length > 0) {
    return {
      builderId,
      displayName,
      tileName,
      status: 'exact',
      rule: `Exact part.name (${exactList[0].variantId})`,
      matchedVariants: [exactList[0].variantId],
    };
  }

  return {
    builderId,
    displayName,
    tileName,
    status: 'unresolved',
    rule: 'Missing mapping',
    matchedVariants: [],
  };
}

export function resolveAllTreeParts(
  tree: TechTreeFile,
  aliases: Record<string, string | string[]>,
  catalog: CatalogEntry[]
): ResolvedPartInfo[] {
  const out: ResolvedPartInfo[] = [];
  for (const el of tree.elements) {
    for (const p of el.parts ?? []) {
      out.push(resolvePart(p.id, p.name || p.id, el.name_ID, aliases, catalog));
    }
  }
  return out;
}
