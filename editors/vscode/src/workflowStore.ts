import * as vscode from 'vscode';
import { WorkflowListing } from './listing';
import { listWorkflow, planWorkflow } from './loomCli';
import { WorkflowPlan } from './variables';
import { excludeGlob, workflowGlob } from './workflows';

export type ListingResult = { listing: WorkflowListing } | { error: unknown };

/** The workspace's Loom workflows and, once asked for, their targets. Listings are cached until a file changes. */
export class WorkflowStore implements vscode.Disposable {
  private readonly listings = new Map<string, Promise<ListingResult>>();
  private readonly plans = new Map<string, Promise<WorkflowPlan | undefined>>();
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
      this.plans.delete(uri.fsPath);
      // A JSON project can "include" another, so a change to one may change any of their targets.
      if (uri.fsPath.endsWith('.loom.json')) {
        for (const file of [...this.listings.keys()].filter((file) => file.endsWith('.loom.json'))) {
          this.listings.delete(file);
          this.plans.delete(file);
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
    this.plans.clear();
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

  /** The steps of all the workflow's targets, cached like the listing. Undefined when there's no plan to read, as with a Loom before 0.15.0. */
  plan(file: vscode.Uri): Promise<WorkflowPlan | undefined> {
    let result = this.plans.get(file.fsPath);
    if (result === undefined) {
      result = this.readPlan(file).catch(() => undefined);
      this.plans.set(file.fsPath, result);
    }
    return result;
  }

  private async readPlan(file: vscode.Uri): Promise<WorkflowPlan | undefined> {
    // One after the other: each builds a C# workflow, and two builds at once would get in each other's way.
    const listed = await this.listing(file);
    if (!('listing' in listed) || listed.listing.targets.length === 0) {
      return undefined;
    }
    const loomPath = vscode.workspace.getConfiguration('loom', file).get<string>('path', '');
    return planWorkflow(file.fsPath, loomPath, listed.listing.targets.map((target) => target.name));
  }

  dispose(): void {
    for (const disposable of this.disposables) {
      disposable.dispose();
    }
  }
}
