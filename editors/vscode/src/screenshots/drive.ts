// Runs inside the VS Code that screenshots/take.mjs opens: sets up each scene with VS Code
// commands and captures the window (screenshots/capture-window.ps1) into media/.
import { execFileSync } from 'node:child_process';
import * as os from 'node:os';
import * as path from 'node:path';
import * as vscode from 'vscode';

const media = process.env.LOOM_SCREENSHOTS!;
const captureScript = process.env.LOOM_CAPTURE!;

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function capture(name: string): void {
  console.log(captureTo(path.join(media, `${name}.png`)));
}

async function clearNotifications(): Promise<void> {
  await vscode.commands.executeCommand('notifications.clearAll');
  await sleep(300);
}

const scratch = path.join(os.tmpdir(), 'loom-screenshot-scratch.png');

/** Sets the window to the screenshot size (the capture itself is thrown away). */
function resizeWindow(): void {
  captureTo(scratch, ['-Resize']);
}

/** Clicks at a point in the screenshot's coordinates, for what no command does. */
function click(x: number, y: number): void {
  captureTo(scratch, ['-ClickAt', `${x},${y}`]);
}

function captureTo(file: string, extra: string[] = []): string {
  const args = ['-NoProfile', '-File', captureScript, '-Out', file, '-ProcessId', String(process.ppid), ...extra];
  return execFileSync('pwsh', args, { encoding: 'utf8' }).trim();
}

function workspaceFile(name: string): vscode.Uri {
  return vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0].uri, name);
}

async function open(name: string, line: number, character = 0): Promise<vscode.TextEditor> {
  const editor = await vscode.window.showTextDocument(workspaceFile(name), { preview: false });
  const position = new vscode.Position(line, character);
  editor.selection = new vscode.Selection(position, position);
  editor.revealRange(new vscode.Range(position, position), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
  return editor;
}

function lineOf(editor: vscode.TextEditor, text: string): number {
  const line = editor.document.getText().split(/\r?\n/).findIndex((l) => l.includes(text));
  if (line < 0) {
    throw new Error(`"${text}" isn't in ${editor.document.fileName}`);
  }
  return line;
}

async function command(id: string, ...args: unknown[]): Promise<void> {
  await vscode.commands.executeCommand(id, ...args);
}

async function revertAll(): Promise<void> {
  for (const document of vscode.workspace.textDocuments) {
    if (document.isDirty) {
      await vscode.window.showTextDocument(document);
      await command('workbench.action.files.revert');
    }
  }
}

export async function run(): Promise<void> {
  // Layout: the Explorer showing only the Loom Targets view, no panel, the window at a fixed size.
  await command('workbench.action.closeAllEditors');
  await command('workbench.action.closePanel');
  await command('workbench.action.closeAuxiliaryBar');
  await command('workbench.view.explorer');
  // The Targets view must be showing first: the Explorer won't hide its last visible view.
  await command('loomTargets.focus');
  await sleep(1500);
  for (const view of ['workbench.explorer.fileView', 'outline', 'timeline']) {
    await command(`${view}.removeView`).then(undefined, (error: unknown) => console.log(`${view}: ${String(error)}`));
  }
  await command('loomTargets.focus');
  resizeWindow();
  // Wider: with the sidebar focused, this resizes the sidebar.
  await command('workbench.action.increaseViewSize');
  // Collapse the Explorer's folder section (no command does), so the Targets view has the sidebar.
  click(150, 43);
  // Both workflows list their targets; the C# one is built first.
  await sleep(20000);

  // 1. The Targets view beside a C# workflow.
  const workflow = await open('workflow.loom.cs', 0);
  await command('loomTargets.focus');
  await sleep(1500);
  await vscode.window.showTextDocument(workflow.document);
  await sleep(500);
  await clearNotifications();
  capture('targets');

  // 2. Completion of task names, from the schema.
  let deploy = await open('deploy.loom.json', 0);
  const pushLine = lineOf(deploy, '"docker-push"');
  const nameAt = deploy.document.lineAt(pushLine).text.indexOf('"docker-push"') + 1;
  // Empty the task name, with the cursor inside it: the suggestions are every task.
  await deploy.edit((edit) => edit.delete(new vscode.Range(pushLine, nameAt, pushLine, nameAt + 'docker-push'.length)));
  const inside = new vscode.Position(pushLine, nameAt);
  deploy.selection = new vscode.Selection(inside, inside);
  deploy.revealRange(new vscode.Range(inside, inside), vscode.TextEditorRevealType.InCenter);
  await sleep(1500);
  await command('editor.action.triggerSuggest');
  await sleep(2000);
  await clearNotifications();
  capture('completion');
  await command('hideSuggestWidget');
  await revertAll();

  // 3. Validation: a misspelled input, with the schema's message in the hover.
  deploy = await open('deploy.loom.json', 0);
  const sourceLine = lineOf(deploy, '"source"');
  const sourceAt = deploy.document.lineAt(sourceLine).text.indexOf('"source"');
  await deploy.edit((edit) =>
    edit.replace(new vscode.Range(sourceLine, sourceAt, sourceLine, sourceAt + '"source"'.length), '"sorce"'),
  );
  const onTypo = new vscode.Position(sourceLine, sourceAt + 3);
  deploy.selection = new vscode.Selection(onTypo, onTypo);
  deploy.revealRange(new vscode.Range(onTypo, onTypo), vscode.TextEditorRevealType.InCenter);
  await sleep(2500);
  await command('editor.action.showHover');
  await sleep(1500);
  await clearNotifications();
  capture('validation');
  await command('editor.action.hideHover').then(undefined, () => undefined);
  await revertAll();

  // 4. A failed run: the step's error in the Problems panel and on its line.
  const tasks = await vscode.tasks.fetchTasks({ type: 'loom' });
  const smoke = tasks.find((t) => t.definition.file === 'deploy.loom.json' && t.definition.target === 'smoke-test');
  if (smoke === undefined) {
    throw new Error(`No smoke-test task among: ${tasks.map((t) => t.name).join(', ')}`);
  }
  const ended = new Promise<void>((resolve) => {
    const listener = vscode.tasks.onDidEndTaskProcess(() => {
      listener.dispose();
      resolve();
    });
  });
  await vscode.tasks.executeTask(smoke);
  await ended;
  await sleep(2000);
  const [problem] = vscode.languages.getDiagnostics(workspaceFile('deploy.loom.json'));
  deploy = await open('deploy.loom.json', problem?.range.start.line ?? 0, problem?.range.start.character ?? 0);
  await command('workbench.actions.view.problems');
  await sleep(1500);
  await vscode.window.showTextDocument(deploy.document);
  await sleep(500);
  await clearNotifications();
  capture('problems');
}
