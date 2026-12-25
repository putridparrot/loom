import * as vscode from 'vscode';
import { variableAt, variableHover } from './variables';
import { WorkflowStore } from './workflowStore';

export const workflowDocuments: vscode.DocumentSelector = [
  { scheme: 'file', pattern: '**/*.loom.cs' },
  { scheme: 'file', pattern: '**/*.loom.json' },
];

/** Hovering over a `$(name)` in a workflow says which step sets it, or which parameter it is. */
export class VariableHoverProvider implements vscode.HoverProvider {
  constructor(private readonly store: WorkflowStore) {}

  async provideHover(
    document: vscode.TextDocument,
    position: vscode.Position,
    token: vscode.CancellationToken,
  ): Promise<vscode.Hover | undefined> {
    const reference = variableAt(document.lineAt(position.line).text, position.character);
    if (reference === undefined) {
      return undefined;
    }

    const listed = await this.store.listing(document.uri);
    if (!('listing' in listed) || token.isCancellationRequested) {
      return undefined;
    }

    const plan = await this.store.plan(document.uri);
    const text = variableHover(reference.name, listed.listing, plan);
    if (text === undefined || token.isCancellationRequested) {
      return undefined;
    }
    return new vscode.Hover(
      new vscode.MarkdownString(text),
      new vscode.Range(position.line, reference.start, position.line, reference.end),
    );
  }
}
