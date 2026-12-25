import { execFile } from 'node:child_process';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import { parseListing, WorkflowListing } from './listing';
import { parsePlan, WorkflowPlan } from './variables';
import { CommandLine, commandLine, RunRequest, workflowKind } from './workflows';

export const toolPackage = 'LoomRunner.Cli';

/** Thrown when a JSON project can't be listed because the `loom` tool isn't installed. */
export class LoomNotFoundError extends Error {
  constructor() {
    super(`The loom tool isn't installed. Install it with: dotnet tool install -g ${toolPackage}`);
  }
}

interface ProcessResult {
  stdout: string;
  stderr: string;
}

function run(command: string, args: string[], cwd: string, timeoutMs: number): Promise<ProcessResult> {
  return new Promise((resolve, reject) => {
    execFile(
      command,
      args,
      { cwd, timeout: timeoutMs, maxBuffer: 16 * 1024 * 1024, windowsHide: true },
      (error, stdout, stderr) => {
        if (error) {
          reject(Object.assign(error, { stdout, stderr }));
        } else {
          resolve({ stdout, stderr });
        }
      },
    );
  });
}

function isNotFound(error: unknown): boolean {
  return (error as NodeJS.ErrnoException)?.code === 'ENOENT';
}

/** Where a global `dotnet tool install` puts `loom`; used when VS Code started before it was on PATH. */
export function dotnetToolsLoom(): string {
  return path.join(os.homedir(), '.dotnet', 'tools', process.platform === 'win32' ? 'loom.exe' : 'loom');
}

/**
 * The `loom` command to use: the setting when it's set, then `loom` on PATH, then ~/.dotnet/tools.
 * Undefined when none of them works.
 */
export async function findLoom(configuredPath: string): Promise<string | undefined> {
  const candidates = configuredPath.trim() !== '' ? [configuredPath.trim()] : ['loom', dotnetToolsLoom()];
  for (const candidate of candidates) {
    if (candidate !== 'loom' && !fs.existsSync(candidate)) {
      continue;
    }
    try {
      await run(candidate, ['--version'], os.homedir(), 30_000);
      return candidate;
    } catch {
      // Try the next one.
    }
  }
  return undefined;
}

/**
 * Lists a workflow's targets with `--list --json`. A C# workflow is built first by `dotnet run`,
 * which can take a while the first time.
 */
export async function listWorkflow(file: string, configuredLoomPath: string): Promise<WorkflowListing> {
  const line = await workflowCommand(file, configuredLoomPath, { list: true });
  try {
    const { stdout } = await run(line.command, line.args, line.cwd, 5 * 60_000);
    return parseListing(stdout);
  } catch (error) {
    if (isNotFound(error)) {
      throw new Error(`Couldn't start '${line.command}'. Is the .NET SDK installed?`);
    }
    const output = error as Partial<ProcessResult> & Error;
    const detail = (output.stderr?.trim() || output.stdout?.trim() || output.message).split(/\r?\n/).slice(-5).join('\n');
    throw new Error(`Couldn't list the targets of ${path.basename(file)}:\n${detail}`);
  }
}

/**
 * Reads the plan for the given targets with `--dry-run --json`, which runs none of their steps. Fails with
 * a Loom before 0.15.0, which refuses the two options together.
 */
export async function planWorkflow(file: string, configuredLoomPath: string, targets: string[]): Promise<WorkflowPlan> {
  const line = await workflowCommand(file, configuredLoomPath, { plan: targets });
  try {
    const { stdout } = await run(line.command, line.args, line.cwd, 5 * 60_000);
    return parsePlan(stdout);
  } catch (error) {
    // A plan with problems, such as a parameter without a value, exits with 1 but is still a plan.
    const { stdout } = error as Partial<ProcessResult>;
    if (stdout?.trimStart().startsWith('{')) {
      return parsePlan(stdout);
    }
    throw error;
  }
}

async function workflowCommand(file: string, configuredLoomPath: string, request: RunRequest): Promise<CommandLine> {
  let loomPath = 'loom';
  if (workflowKind(file) === 'json') {
    const found = await findLoom(configuredLoomPath);
    if (found === undefined) {
      throw new LoomNotFoundError();
    }
    loomPath = found;
  }

  return commandLine(file, loomPath, request);
}
