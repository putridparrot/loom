import * as path from 'node:path';

/** A C# workflow (`*.loom.cs`, a file-based app run with `dotnet run`) or a JSON project (`*.loom.json`, run with `loom run`). */
export type WorkflowKind = 'csharp' | 'json';

export const workflowGlob = '**/*.{loom.cs,loom.json}';
export const excludeGlob = '**/{node_modules,bin,obj,.git}/**';

export function workflowKind(file: string): WorkflowKind | undefined {
  const name = path.basename(file).toLowerCase();
  if (name.endsWith('.loom.cs')) {
    return 'csharp';
  }
  if (name.endsWith('.loom.json')) {
    return 'json';
  }
  return undefined;
}

export interface RunRequest {
  /** The target to run; the workflow's default target when left out. */
  target?: string;
  dryRun?: boolean;
  /** Run a git hook's targets (`--hook`) for the files it's about, instead of a target. */
  hook?: string;
  /** Print the plan for these targets as JSON (`--dry-run --json`) instead of running anything. Needs Loom 0.15.0. */
  plan?: string[];
  /** List the targets as JSON (`--list --json`) instead of running anything. */
  list?: boolean;
  /** Write a run report there (`--report`), which the extension reads for failures. */
  reportPath?: string;
}

export interface CommandLine {
  command: string;
  args: string[];
  /** The workflow's folder: workflows resolve their paths from there. */
  cwd: string;
}

/** How to run a workflow file. `loomPath` is only used for JSON projects. */
export function commandLine(file: string, loomPath: string, request: RunRequest = {}): CommandLine {
  const kind = workflowKind(file);
  if (kind === undefined) {
    throw new Error(`Not a Loom workflow: ${file}`);
  }

  const loomArgs: string[] = [];
  if (request.list) {
    loomArgs.push('--list', '--json');
  } else if (request.plan) {
    loomArgs.push('--dry-run', '--json', ...request.plan.flatMap((target) => ['--target', target]));
  } else {
    if (request.hook) {
      loomArgs.push('--hook', request.hook);
    } else if (request.target) {
      loomArgs.push('--target', request.target);
    }
    if (request.dryRun) {
      loomArgs.push('--dry-run');
    }
    if (request.reportPath) {
      loomArgs.push('--report', request.reportPath);
    }
  }

  const name = path.basename(file);
  const cwd = path.dirname(file);
  return kind === 'csharp'
    ? { command: 'dotnet', args: ['run', name, ...(loomArgs.length > 0 ? ['--', ...loomArgs] : [])], cwd }
    : { command: loomPath, args: ['run', name, ...loomArgs], cwd };
}
