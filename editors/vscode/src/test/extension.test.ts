import * as assert from 'node:assert';
import * as vscode from 'vscode';

// Runs inside VS Code, with test-fixtures/workspace open (see .vscode-test.mjs).
suite('extension', () => {
  suiteSetup(async () => {
    const extension = vscode.extensions.getExtension('putridparrot.loomrunner');
    assert.ok(extension, 'the extension is installed');
    await extension.activate();
  });

  test('registers its commands', async () => {
    const commands = await vscode.commands.getCommands(true);
    for (const command of ['loom.runTarget', 'loom.dryRun', 'loom.refresh', 'loom.installTool']) {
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

  // Needs a built loom tool: CI sets LOOM_TEST_PATH to src/Loom.Cli's output.
  test('provides a task for each target of a JSON project', async function () {
    const loomPath = process.env.LOOM_TEST_PATH;
    if (!loomPath) {
      this.skip();
    }
    await vscode.workspace.getConfiguration('loom').update('path', loomPath, vscode.ConfigurationTarget.Workspace);
    try {
      const tasks = await vscode.tasks.fetchTasks({ type: 'loom' });
      const build = tasks.find((task) => task.name === 'build');
      assert.ok(build, `a "build" task, among: ${tasks.map((task) => task.name).join(', ')}`);
      assert.strictEqual(build.detail, 'Say hello');
      assert.strictEqual(build.group?.id, vscode.TaskGroup.Build.id);
    } finally {
      await vscode.workspace.getConfiguration('loom').update('path', undefined, vscode.ConfigurationTarget.Workspace);
    }
  });
});
