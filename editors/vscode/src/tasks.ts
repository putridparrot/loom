import * as path from 'node:path';
import * as vscode from 'vscode';
import { findLoom } from './loomCli';
import { WorkflowStore } from './workflowStore';
import { commandLine } from './workflows';

export const taskType = 'loom';

export interface LoomTaskDefinition extends vscode.TaskDefinition {
  /** The workflow file, relative to the workspace folder. */
  file: string;
  target?: string;
  dryRun?: boolean;
}

async function loomPathFor(file: vscode.Uri): Promise<string> {
  const configured = vscode.workspace.getConfiguration('loom', file).get<string>('path', '');
  // When it isn't found, still run 'loom', so the terminal shows why it failed.
  return (await findLoom(configured)) ?? (configured.trim() || 'loom');
}

function taskName(definition: LoomTaskDefinition, showFile: boolean): string {
  let name = definition.target ?? 'default target';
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
  const line = commandLine(file.fsPath, await loomPathFor(file), definition);
  const task = new vscode.Task(
    definition,
    folder,
    taskName(definition, options.showFile),
    'loom',
    new vscode.ProcessExecution(line.command, line.args, { cwd: line.cwd }),
    [],
  );
  task.detail = options.detail;
  task.presentationOptions = { reveal: vscode.TaskRevealKind.Always, clear: true };
  return task;
}

/** A task that runs one target of a workflow file (or its default target when target is left out). */
export async function createTask(file: vscode.Uri, target?: string, dryRun = false): Promise<vscode.Task> {
  const folder = vscode.workspace.getWorkspaceFolder(file);
  if (folder === undefined) {
    throw new Error(`${file.fsPath} isn't in the workspace.`);
  }
  const definition: LoomTaskDefinition = {
    type: taskType,
    file: path.relative(folder.uri.fsPath, file.fsPath).split(path.sep).join('/'),
    target,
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
    // Keep the name and the problem matchers tasks.json gave the task.
    return new vscode.Task(
      definition,
      folder,
      task.name,
      task.source,
      resolved.execution,
      task.problemMatchers,
    );
  }
}
