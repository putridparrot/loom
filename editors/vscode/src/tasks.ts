import { createHash } from 'node:crypto';
import * as fs from 'node:fs';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { findLoom } from './loomCli';
import { WorkflowStore } from './workflowStore';
import { commandLine, workflowKind } from './workflows';

export const taskType = 'loom';

let reportDirectory: string | undefined;

/** Where runs write their reports (`--report`), for RunDiagnostics to read. Set once on activation. */
export function useReportDirectory(directory: string): void {
  reportDirectory = directory;
}

/** The workflow file a Loom task runs, and the report a real run (not a dry run) writes. */
export function taskFiles(task: vscode.Task): { file: vscode.Uri; reportPath?: string } | undefined {
  const definition = task.definition as LoomTaskDefinition;
  const folder = task.scope;
  if (definition.type !== taskType || typeof definition.file !== 'string' || folder === undefined || typeof folder === 'number') {
    return undefined;
  }
  const file = vscode.Uri.joinPath(folder.uri, definition.file);
  return { file, reportPath: definition.dryRun ? undefined : reportPathFor(file, definition.hook ?? definition.target) };
}

function reportPathFor(file: vscode.Uri, target: string | undefined): string | undefined {
  if (reportDirectory === undefined) {
    return undefined;
  }
  const id = createHash('sha256').update(`${file.fsPath}\n${target ?? ''}`).digest('hex').slice(0, 16);
  return path.join(reportDirectory, `${id}.json`);
}

export interface LoomTaskDefinition extends vscode.TaskDefinition {
  /** The workflow file, relative to the workspace folder. */
  file: string;
  target?: string;
  /** A git hook whose targets to run, instead of a target. */
  hook?: string;
  dryRun?: boolean;
}

async function loomPathFor(file: vscode.Uri): Promise<string> {
  const configured = vscode.workspace.getConfiguration('loom', file).get<string>('path', '');
  // When it isn't found, still run 'loom', so the terminal shows why it failed.
  return (await findLoom(configured)) ?? (configured.trim() || 'loom');
}

function taskName(definition: LoomTaskDefinition, showFile: boolean): string {
  let name = definition.hook !== undefined ? `${definition.hook} hook` : (definition.target ?? 'default target');
  if (definition.dryRun) {
    name += ' (dry run)';
  }
  return showFile ? `${name} - ${definition.file}` : name;
}

async function buildTask(
  folder: vscode.WorkspaceFolder,
  definition: LoomTaskDefinition,
  options: { showFile: boolean; detail?: string },
): Promise<vscode.Task> {
  const file = vscode.Uri.joinPath(folder.uri, definition.file);
  const reportPath = definition.dryRun ? undefined : reportPathFor(file, definition.hook ?? definition.target);
  if (reportPath !== undefined) {
    fs.mkdirSync(path.dirname(reportPath), { recursive: true });
  }
  const line = commandLine(file.fsPath, await loomPathFor(file), { ...definition, reportPath });
  const task = new vscode.Task(
    definition,
    folder,
    taskName(definition, options.showFile),
    'loom',
    new vscode.ProcessExecution(line.command, line.args, { cwd: line.cwd }),
    // A C# workflow is compiled first: its compile errors link to their line. Failed steps come from the run report.
    workflowKind(file.fsPath) === 'csharp' ? ['$msCompile'] : [],
  );
  task.detail = options.detail;
  task.presentationOptions = { reveal: vscode.TaskRevealKind.Always, clear: true };
  return task;
}

/** A task that runs one target of a workflow file (or its default target when target is left out), or a git hook's. */
export async function createTask(file: vscode.Uri, target?: string, dryRun = false, hook?: string): Promise<vscode.Task> {
  const folder = vscode.workspace.getWorkspaceFolder(file);
  if (folder === undefined) {
    throw new Error(`${file.fsPath} isn't in the workspace.`);
  }
  const definition: LoomTaskDefinition = {
    type: taskType,
    file: path.relative(folder.uri.fsPath, file.fsPath).split(path.sep).join('/'),
    target,
    ...(hook !== undefined ? { hook } : {}),
    ...(dryRun ? { dryRun: true } : {}),
  };
  return buildTask(folder, definition, { showFile: true });
}

/** A VS Code task for each target of each workflow, under "Run Task" > "loom". */
export class LoomTaskProvider implements vscode.TaskProvider {
  constructor(private readonly store: WorkflowStore) {}

  async provideTasks(): Promise<vscode.Task[]> {
    const files = await this.store.workflowFiles();
    const tasks: vscode.Task[] = [];
    for (const file of files) {
      const folder = vscode.workspace.getWorkspaceFolder(file);
      const result = await this.store.listing(file);
      if (folder === undefined || !('listing' in result)) {
        continue;
      }
      const relative = path.relative(folder.uri.fsPath, file.fsPath).split(path.sep).join('/');
      for (const target of result.listing.targets) {
        const task = await buildTask(
          folder,
          { type: taskType, file: relative, target: target.name },
          { showFile: files.length > 1, detail: target.description ?? undefined },
        );
        if (target.default) {
          task.group = vscode.TaskGroup.Build;
        }
        tasks.push(task);
      }
    }
    return tasks;
  }

  /** Fills in how to run a "loom" task written in tasks.json. */
  async resolveTask(task: vscode.Task): Promise<vscode.Task | undefined> {
    const definition = task.definition as LoomTaskDefinition;
    const folder = task.scope;
    if (typeof definition.file !== 'string' || folder === undefined || typeof folder === 'number') {
      return undefined;
    }
    const resolved = await buildTask(folder, definition, { showFile: true });
    // Keep the name, and the problem matchers when tasks.json gives any.
    return new vscode.Task(
      definition,
      folder,
      task.name,
      task.source,
      resolved.execution,
      task.problemMatchers.length > 0 ? task.problemMatchers : resolved.problemMatchers,
    );
  }
}
