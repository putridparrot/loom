import * as assert from 'node:assert';
import * as vscode from 'vscode';
import { TargetsView } from '../targetsView';
import { WorkflowStore } from '../workflowStore';

// Runs inside VS Code, with test-fixtures/workspace open (see .vscode-test.mjs).
suite('extension', () => {
  suiteSetup(async () => {
    const extension = vscode.extensions.getExtension('putridparrot.loomrunner');
    assert.ok(extension, 'the extension is installed');
    await extension.activate();
  });

  test('registers its commands', async () => {
    const commands = await vscode.commands.getCommands(true);
    for (const command of ['loom.runTarget', 'loom.dryRun', 'loom.runHook', 'loom.refresh', 'loom.installTool']) {
      assert.ok(commands.includes(command), command);
    }
  });

  test('validates *.loom.json with the bundled schema', () => {
    const extension = vscode.extensions.getExtension('putridparrot.loomrunner')!;
    const validation = extension.packageJSON.contributes.jsonValidation[0];
    assert.strictEqual(validation.fileMatch, '*.loom.json');
    const schema = vscode.Uri.joinPath(extension.extensionUri, validation.url);
    return vscode.workspace.fs.stat(schema);
  });

  // The tests below need a built loom tool: CI sets LOOM_TEST_PATH to src/Loom.Cli's output.
  suite('with loom', () => {
    suiteSetup(async function () {
      const loomPath = process.env.LOOM_TEST_PATH;
      if (!loomPath) {
        this.skip();
      }
      await vscode.workspace.getConfiguration('loom').update('path', loomPath, vscode.ConfigurationTarget.Workspace);
    });

    suiteTeardown(async () => {
      await vscode.workspace.getConfiguration('loom').update('path', undefined, vscode.ConfigurationTarget.Workspace);
    });

    async function loomTask(file: string, target: string): Promise<vscode.Task> {
      const tasks = await vscode.tasks.fetchTasks({ type: 'loom' });
      const task = tasks.find((t) => t.definition.file === file && t.definition.target === target);
      assert.ok(task, `a task for ${file} ${target}, among: ${tasks.map((t) => t.name).join(', ')}`);
      return task;
    }

    test('provides a task for each target of a JSON project', async () => {
      const build = await loomTask('demo.loom.json', 'build');
      assert.strictEqual(build.name, 'build - demo.loom.json');
      assert.strictEqual(build.detail, 'Say hello');
      assert.strictEqual(build.group?.id, vscode.TaskGroup.Build.id);
    });

    test("lists a project's git hooks after its targets", async () => {
      const store = new WorkflowStore();
      try {
        const view = new TargetsView(store);
        const demo = (await view.getChildren()).find((node) => node.kind === 'workflow' && node.file.path.endsWith('/demo.loom.json'));
        const items = (await view.getChildren(demo)).map((node) => view.getTreeItem(node));
        assert.deepStrictEqual(
          items.map((item) => [item.label, item.contextValue]),
          [
            ['build', 'loomTarget'],
            ['pre-commit', 'loomHook'],
          ],
        );
      } finally {
        store.dispose();
      }
    });

    test('hovering over a variable says which step sets it, or that it is a parameter', async () => {
      const file = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0].uri, 'variables.loom.json');
      const document = await vscode.workspace.openTextDocument(file);
      const hoverOver = async (text: string): Promise<string> => {
        const position = document.positionAt(document.getText().indexOf(text) + 3);
        const hovers = await vscode.commands.executeCommand<vscode.Hover[]>('vscode.executeHoverProvider', file, position);
        return hovers.flatMap((hover) => hover.contents.map((content) => (typeof content === 'string' ? content : content.value))).join('\n');
      };

      assert.match(await hoverOver('$(sdk_version)'), /Set by `Read SDK version` \(`exec`\) in target `version`/);
      assert.match(await hoverOver('$(api_key)'), /Parameter: Never given, so the dry run has a problem \(required\)/);
    });

    test("shows a failed step in the Problems panel, on the step's line", async () => {
      const task = await loomTask('failing.loom.json', 'broken');
      const file = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0].uri, 'failing.loom.json');

      const changed = new Promise<void>((resolve) => {
        const listener = vscode.languages.onDidChangeDiagnostics((e) => {
          if (e.uris.some((uri) => uri.fsPath === file.fsPath) && vscode.languages.getDiagnostics(file).length > 0) {
            listener.dispose();
            resolve();
          }
        });
      });
      await vscode.tasks.executeTask(task);
      await changed;

      const [diagnostic] = vscode.languages.getDiagnostics(file);
      assert.strictEqual(diagnostic.source, 'loom');
      assert.strictEqual(diagnostic.range.start.line, 5);
      assert.match(diagnostic.message, /^\[broken\] explode: Step 'explode': 'dotnet' exited with code 1\.$/);
    });
  });
});
