import * as path from 'node:path';
import * as vscode from 'vscode';
import { canRunHook, HookInfo, hookTooltip, TargetInfo, targetTooltip, WorkflowListing } from './listing';
import { LoomNotFoundError } from './loomCli';
import { WorkflowStore } from './workflowStore';

export type Node = WorkflowNode | TargetNode | HookNode | MessageNode;

export class WorkflowNode {
  readonly kind = 'workflow';
  constructor(readonly file: vscode.Uri) {}
}

export class TargetNode {
  readonly kind = 'target';
  constructor(
    readonly file: vscode.Uri,
    readonly target: TargetInfo,
    readonly listing: WorkflowListing,
  ) {}
}

export class HookNode {
  readonly kind = 'hook';
  constructor(
    readonly file: vscode.Uri,
    readonly hook: HookInfo,
  ) {}
}

export class MessageNode {
  readonly kind = 'message';
  constructor(
    readonly text: string,
    readonly tooltip: string,
    readonly command?: vscode.Command,
  ) {}
}

/** The "Loom Targets" view in the Explorer: each workflow file, with its targets and git hooks underneath. */
export class TargetsView implements vscode.TreeDataProvider<Node> {
  private readonly changed = new vscode.EventEmitter<Node | undefined>();
  readonly onDidChangeTreeData = this.changed.event;

  constructor(private readonly store: WorkflowStore) {
    store.onDidChange(() => this.changed.fire(undefined));
  }

  async getChildren(node?: Node): Promise<Node[]> {
    if (node === undefined) {
      return (await this.store.workflowFiles()).map((file) => new WorkflowNode(file));
    }
    if (node.kind !== 'workflow') {
      return [];
    }

    const result = await this.store.listing(node.file);
    if ('listing' in result) {
      return result.listing.targets.length === 0
        ? [new MessageNode('No targets', 'This workflow has no targets.')]
        : [
            ...result.listing.targets.map((target) => new TargetNode(node.file, target, result.listing)),
            ...result.listing.hooks.map((hook) => new HookNode(node.file, hook)),
          ];
    }
    if (result.error instanceof LoomNotFoundError) {
      return [
        new MessageNode('Install the loom tool...', result.error.message, {
          command: 'loom.installTool',
          title: 'Install the loom Tool',
        }),
      ];
    }
    const message = result.error instanceof Error ? result.error.message : String(result.error);
    return [new MessageNode("Couldn't list the targets", message)];
  }

  getTreeItem(node: Node): vscode.TreeItem {
    switch (node.kind) {
      case 'workflow': {
        const item = new vscode.TreeItem(path.basename(node.file.fsPath), vscode.TreeItemCollapsibleState.Expanded);
        item.resourceUri = node.file;
        // The folder it's in, relative to the workspace: nothing for a workflow at the top.
        const multiRoot = (vscode.workspace.workspaceFolders?.length ?? 0) > 1;
        const folder = path.posix.dirname(vscode.workspace.asRelativePath(node.file, multiRoot));
        item.description = folder === '.' ? '' : folder;
        item.tooltip = node.file.fsPath;
        item.contextValue = 'loomWorkflow';
        item.command = { command: 'vscode.open', title: 'Open', arguments: [node.file] };
        return item;
      }
      case 'target': {
        const item = new vscode.TreeItem(node.target.name, vscode.TreeItemCollapsibleState.None);
        item.description = [node.target.default ? 'default' : '', node.target.description ?? '']
          .filter((part) => part !== '')
          .join(' · ');
        item.tooltip = targetTooltip(node.target, node.listing);
        item.iconPath = new vscode.ThemeIcon(node.target.default ? 'star-full' : 'symbol-event');
        item.contextValue = 'loomTarget';
        return item;
      }
      case 'hook': {
        const item = new vscode.TreeItem(node.hook.name, vscode.TreeItemCollapsibleState.None);
        item.description = `git hook · ${node.hook.targets.join(', ')}`;
        item.tooltip = hookTooltip(node.hook);
        item.iconPath = new vscode.ThemeIcon('git-commit');
        item.contextValue = canRunHook(node.hook) ? 'loomHook' : 'loomMessageHook';
        return item;
      }
      case 'message': {
        const item = new vscode.TreeItem(node.text, vscode.TreeItemCollapsibleState.None);
        item.tooltip = node.tooltip;
        item.iconPath = new vscode.ThemeIcon(node.command ? 'cloud-download' : 'warning');
        item.command = node.command;
        return item;
      }
    }
  }
}
