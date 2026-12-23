import * as vscode from 'vscode';
import { WorkflowListing } from './listing';
import { listWorkflow } from './loomCli';
import { excludeGlob, workflowGlob } from './workflows';

export type ListingResult = { listing: WorkflowListing } | { error: unknown };

/** The workspace's Loom workflows and, once asked for, their targets. Listings are cached until a file changes. */
export class WorkflowStore implements vscode.Disposable {
  private readonly listings = new Map<string, Promise<ListingResult>>();
  private files: vscode.Uri[] | undefined;
  private readonly changed = new vscode.EventEmitter<void>();
  private readonly disposables: vscode.Disposable[] = [this.changed];

  /** Fires when the workflow files or their targets may have changed. */
  readonly onDidChange = this.changed.event;

  constructor() {
    const watcher = vscode.workspace.createFileSystemWatcher(workflowGlob);
    // A C# workflow's targets can also depend on files it includes; Refresh covers those.
    const forget = (uri: vscode.Uri) => {
      this.listings.delete(uri.fsPath);
      // A JSON project can "include" another, so a change to one may change any of their targets.
      if (uri.fsPath.endsWith('.loom.json')) {
        for (const file of [...this.listings.keys()].filter((file) => file.endsWith('.loom.json'))) {
          this.listings.delete(file);
        }
      }
      this.changed.fire();
    };
    const reset = () => this.refresh();
    this.disposables.push(
      watcher,
      watcher.onDidChange(forget),
      watcher.onDidCreate(reset),
      watcher.onDidDelete(reset),
      vscode.workspace.onDidChangeWorkspaceFolders(reset),
      vscode.workspace.onDidChangeConfiguration((e) => {
        if (e.affectsConfiguration('loom')) {
          reset();
        }
      }),
    );
  }

  refresh(): void {
    this.files = undefined;
    this.listings.clear();
    this.changed.fire();
  }

  async workflowFiles(): Promise<vscode.Uri[]> {
    if (this.files === undefined) {
      const found = await vscode.workspace.findFiles(workflowGlob, excludeGlob);
      this.files = found.sort((a, b) => a.fsPath.localeCompare(b.fsPath));
      await vscode.commands.executeCommand('setContext', 'loom.hasWorkflows', this.files.length > 0);
    }
    return this.files;
  }

  listing(file: vscode.Uri): Promise<ListingResult> {
    let result = this.listings.get(file.fsPath);
    if (result === undefined) {
      const loomPath = vscode.workspace.getConfiguration('loom', file).get<string>('path', '');
      result = listWorkflow(file.fsPath, loomPath).then(
        (listing) => ({ listing }),
        (error: unknown) => ({ error }),
      );
      this.listings.set(file.fsPath, result);
    }
    return result;
  }

  dispose(): void {
    for (const disposable of this.disposables) {
      disposable.dispose();
    }
  }
}
