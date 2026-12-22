import * as fs from 'node:fs/promises';
import * as vscode from 'vscode';
import { locateFailure, parseReportFailures } from './failures';
import { taskFiles } from './tasks';
import { workflowKind } from './workflows';

/**
 * Shows a run's failed steps in the Problems panel, on the lines of the workflow file that define
 * them. Loom tasks write a run report (--report); when a task ends, its failures are read from there.
 * The run itself stays an ordinary terminal process, so its output and Ctrl+C work as usual.
 */
export class RunDiagnostics implements vscode.Disposable {
  private readonly collection = vscode.languages.createDiagnosticCollection('loom');
  private readonly startedAt = new Map<vscode.TaskExecution, number>();
  private readonly disposables: vscode.Disposable[] = [this.collection];

  constructor() {
    this.disposables.push(
      vscode.tasks.onDidStartTaskProcess((e) => {
        const files = taskFiles(e.execution.task);
        if (files?.reportPath !== undefined) {
          this.startedAt.set(e.execution, Date.now());
          this.collection.delete(files.file);
        }
      }),
      vscode.tasks.onDidEndTaskProcess((e) => {
        const started = this.startedAt.get(e.execution);
        this.startedAt.delete(e.execution);
        const files = taskFiles(e.execution.task);
        if (started !== undefined && files?.reportPath !== undefined) {
          void this.report(files.file, files.reportPath, started);
        }
      }),
    );
  }

  private async report(file: vscode.Uri, reportPath: string, started: number): Promise<void> {
    let text: string;
    try {
      const stat = await fs.stat(reportPath);
      // A report left from an earlier run isn't this run's: the run stopped before writing one.
      if (stat.mtimeMs < started - 2000) {
        return;
      }
      text = await fs.readFile(reportPath, 'utf8');
    } catch {
      return;
    }

    let failures;
    try {
      failures = parseReportFailures(text);
    } catch {
      return;
    }

    const kind = workflowKind(file.fsPath);
    if (kind === undefined) {
      return;
    }
    const source = new TextDecoder().decode(await vscode.workspace.fs.readFile(file));
    const diagnostics = failures.map((failure) => {
      const at = locateFailure(kind, source, failure);
      const diagnostic = new vscode.Diagnostic(
        new vscode.Range(at.line, at.start, at.line, at.end),
        `[${failure.target}] ${failure.step}: ${failure.message}`,
        vscode.DiagnosticSeverity.Error,
      );
      diagnostic.source = 'loom';
      return diagnostic;
    });
    this.collection.set(file, diagnostics);
  }

  dispose(): void {
    for (const disposable of this.disposables) {
      disposable.dispose();
    }
  }
}
