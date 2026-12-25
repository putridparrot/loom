import * as vscode from 'vscode';
import { LoomNotFoundError, toolPackage } from './loomCli';
import { RunDiagnostics } from './runDiagnostics';
import { createTask, LoomTaskProvider, taskType, useReportDirectory } from './tasks';
import { HookNode, TargetNode, TargetsView } from './targetsView';
import { VariableHoverProvider, workflowDocuments } from './variableHover';
import { WorkflowStore } from './workflowStore';

export function activate(context: vscode.ExtensionContext): void {
  useReportDirectory(vscode.Uri.joinPath(context.storageUri ?? context.globalStorageUri, 'reports').fsPath);
  const store = new WorkflowStore();
  context.subscriptions.push(
    store,
    new RunDiagnostics(),
    vscode.window.registerTreeDataProvider('loomTargets', new TargetsView(store)),
    vscode.tasks.registerTaskProvider(taskType, new LoomTaskProvider(store)),
    vscode.languages.registerHoverProvider(workflowDocuments, new VariableHoverProvider(store)),
    vscode.commands.registerCommand('loom.runTarget', (node?: TargetNode) => runTarget(store, node, false)),
    vscode.commands.registerCommand('loom.dryRun', (node?: TargetNode) => runTarget(store, node, true)),
    vscode.commands.registerCommand('loom.runHook', (node: HookNode) => runHook(node)),
    vscode.commands.registerCommand('loom.refresh', () => store.refresh()),
    vscode.commands.registerCommand('loom.installTool', () => installTool(store)),
  );
  // Sets the loom.hasWorkflows context, which shows the Targets view.
  void store.workflowFiles();
}

export function deactivate(): void {}

async function runTarget(store: WorkflowStore, node: TargetNode | undefined, dryRun: boolean): Promise<void> {
  const picked = node instanceof TargetNode ? { file: node.file, target: node.target.name } : await pickTarget(store, dryRun);
  if (picked === undefined) {
    return;
  }
  await vscode.tasks.executeTask(await createTask(picked.file, picked.target, dryRun));
}

/** Runs a hook's targets as git would, for the staged files or what else it's about. Only from the view. */
async function runHook(node: HookNode): Promise<void> {
  await vscode.tasks.executeTask(await createTask(node.file, undefined, false, node.hook.name));
}

async function pickTarget(store: WorkflowStore, dryRun: boolean): Promise<{ file: vscode.Uri; target: string } | undefined> {
  const files = await store.workflowFiles();
  if (files.length === 0) {
    void vscode.window.showInformationMessage('There are no Loom workflows (*.loom.cs or *.loom.json) in this workspace.');
    return undefined;
  }

  let file = files[0];
  if (files.length > 1) {
    const choice = await vscode.window.showQuickPick(
      files.map((uri) => ({ label: vscode.workspace.asRelativePath(uri), uri })),
      { title: dryRun ? 'Loom: Dry Run' : 'Loom: Run Target', placeHolder: 'Which workflow?' },
    );
    if (choice === undefined) {
      return undefined;
    }
    file = choice.uri;
  }

  const result = await vscode.window.withProgress(
    { location: vscode.ProgressLocation.Window, title: 'Loom: listing targets' },
    () => store.listing(file),
  );
  if (!('listing' in result)) {
    await showListingError(result.error);
    return undefined;
  }

  const items = result.listing.targets.map((target) => ({
    label: target.name,
    description: target.default ? 'default' : undefined,
    detail: target.description ?? undefined,
  }));
  items.sort((a, b) => Number(b.description === 'default') - Number(a.description === 'default'));
  const choice = await vscode.window.showQuickPick(items, {
    title: dryRun ? 'Loom: Dry Run' : 'Loom: Run Target',
    placeHolder: 'Which target?',
    matchOnDetail: true,
  });
  return choice === undefined ? undefined : { file, target: choice.label };
}

async function showListingError(error: unknown): Promise<void> {
  if (error instanceof LoomNotFoundError) {
    const install = 'Install';
    if ((await vscode.window.showWarningMessage(error.message, install)) === install) {
      await vscode.commands.executeCommand('loom.installTool');
    }
    return;
  }
  void vscode.window.showErrorMessage(error instanceof Error ? error.message : String(error));
}

/** Installs LoomRunner.Cli as a global .NET tool, in a terminal, then lists the targets again. */
async function installTool(store: WorkflowStore): Promise<void> {
  const task = new vscode.Task(
    { type: 'shell' },
    vscode.TaskScope.Global,
    `Install ${toolPackage}`,
    'loom',
    new vscode.ShellExecution('dotnet', ['tool', 'install', '--global', toolPackage]),
    [],
  );
  task.presentationOptions = { reveal: vscode.TaskRevealKind.Always };
  const execution = await vscode.tasks.executeTask(task);
  const finished = vscode.tasks.onDidEndTaskProcess((e) => {
    if (e.execution === execution) {
      finished.dispose();
      store.refresh();
      if (e.exitCode !== 0) {
        void vscode.window.showErrorMessage(
          `Installing ${toolPackage} failed (exit code ${e.exitCode}). If it's already installed, set "loom.path" to the loom tool.`,
        );
      }
    }
  });
}
