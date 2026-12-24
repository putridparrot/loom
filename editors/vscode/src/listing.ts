/** The output of `--list --json` (version 1). */
export interface WorkflowListing {
  workflow: string;
  defaultTarget: string | null;
  targets: TargetInfo[];
  parameters: ParameterInfo[];
  /** Git hooks; none from a Loom before 0.12.0. */
  hooks: HookInfo[];
}

export interface HookInfo {
  name: string;
  targets: string[];
}

export interface TargetInfo {
  name: string;
  description: string | null;
  default: boolean;
  dependsOn: string[];
  requires: string[];
}

export interface ParameterInfo {
  name: string;
  description: string | null;
  required: boolean;
  requiredBy: string[];
  secret: boolean;
  default: string | null;
  fromEnvironment: string | null;
}

export function parseListing(text: string): WorkflowListing {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    throw new Error(`The target list isn't JSON: ${firstLine(text)}`);
  }

  const listing = value as { version?: unknown } & Partial<WorkflowListing>;
  if (typeof listing !== 'object' || listing === null || listing.version !== 1) {
    throw new Error(
      `The target list has an unknown format (version ${String(listing?.version)}). Update the loom tool or this extension.`,
    );
  }
  if (!Array.isArray(listing.targets)) {
    throw new Error('The target list has no targets.');
  }

  return {
    workflow: typeof listing.workflow === 'string' ? listing.workflow : '',
    defaultTarget: typeof listing.defaultTarget === 'string' ? listing.defaultTarget : null,
    targets: listing.targets.map((t) => ({
      name: t.name,
      description: t.description ?? null,
      default: t.default === true,
      dependsOn: t.dependsOn ?? [],
      requires: t.requires ?? [],
    })),
    parameters: (listing.parameters ?? []).map((p) => ({
      name: p.name,
      description: p.description ?? null,
      required: p.required === true,
      requiredBy: p.requiredBy ?? [],
      secret: p.secret === true,
      default: p.default ?? null,
      fromEnvironment: p.fromEnvironment ?? null,
    })),
    hooks: (listing.hooks ?? []).map((h) => ({ name: h.name, targets: h.targets ?? [] })),
  };
}

/** Hooks whose targets need the commit message's file, which only git can give. */
const needMessageFile = ['commit-msg', 'prepare-commit-msg', 'applypatch-msg'];

/** Whether a hook can be tried without committing. */
export function canRunHook(hook: HookInfo): boolean {
  return !needMessageFile.includes(hook.name);
}

/** Hover text for a git hook: what it runs, and for which files. */
export function hookTooltip(hook: HookInfo): string {
  const files =
    hook.name === 'pre-commit' ? 'Runs the targets the staged files affect.' : 'Runs the targets the hook\'s files affect.';
  return [`Git hook: ${hook.name}`, `Targets: ${hook.targets.join(', ')}`, files].join('\n');
}

/** Hover text for a target: its description, dependencies and the parameters it needs. */
export function targetTooltip(target: TargetInfo, listing: WorkflowListing): string {
  const lines: string[] = [];
  lines.push(target.description ?? target.name);
  if (target.default) {
    lines.push('Default target.');
  }
  if (target.dependsOn.length > 0) {
    lines.push(`Depends on: ${target.dependsOn.join(', ')}`);
  }
  const needed = listing.parameters
    .filter((p) => p.required && (p.requiredBy.length === 0 || p.requiredBy.includes(target.name)))
    .map((p) => p.name);
  if (needed.length > 0) {
    lines.push(`Needs: ${needed.join(', ')}`);
  }
  return lines.join('\n');
}

function firstLine(text: string): string {
  const line = text.trim().split(/\r?\n/, 1)[0] ?? '';
  return line.length > 200 ? `${line.slice(0, 200)}...` : line;
}
