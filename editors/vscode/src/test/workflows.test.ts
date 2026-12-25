import * as assert from 'node:assert';
import * as path from 'node:path';
import { commandLine, workflowKind } from '../workflows';

suite('workflows', () => {
  const folder = path.join(path.sep, 'repo', 'build');

  test('workflowKind tells C# workflows from JSON projects', () => {
    assert.strictEqual(workflowKind('workflow.loom.cs'), 'csharp');
    assert.strictEqual(workflowKind(path.join(folder, 'Release.LOOM.JSON')), 'json');
    assert.strictEqual(workflowKind('loom.json'), undefined);
    assert.strictEqual(workflowKind('workflow.cs'), undefined);
  });

  test('a C# workflow runs with dotnet run, from its folder', () => {
    const line = commandLine(path.join(folder, 'workflow.loom.cs'), 'loom', { target: 'test' });
    assert.deepStrictEqual(line, {
      command: 'dotnet',
      args: ['run', 'workflow.loom.cs', '--', '--target', 'test'],
      cwd: folder,
    });
  });

  test('a C# workflow with no options passes no -- separator', () => {
    const line = commandLine(path.join(folder, 'workflow.loom.cs'), 'loom');
    assert.deepStrictEqual(line.args, ['run', 'workflow.loom.cs']);
  });

  test('a JSON project runs with loom run, using the given loom path', () => {
    const line = commandLine(path.join(folder, 'ci.loom.json'), '/tools/loom', { target: 'pack', dryRun: true });
    assert.deepStrictEqual(line, {
      command: '/tools/loom',
      args: ['run', 'ci.loom.json', '--target', 'pack', '--dry-run'],
      cwd: folder,
    });
  });

  test('a git hook runs through the workflow, so a C# one needs no loom tool', () => {
    const line = commandLine(path.join(folder, 'workflow.loom.cs'), 'loom', { hook: 'pre-commit' });
    assert.deepStrictEqual(line.args, ['run', 'workflow.loom.cs', '--', '--hook', 'pre-commit']);
  });

  test('a run can write a report, for its failures', () => {
    const line = commandLine(path.join(folder, 'workflow.loom.cs'), 'loom', { target: 'test', reportPath: '/tmp/r.json' });
    assert.deepStrictEqual(line.args, ['run', 'workflow.loom.cs', '--', '--target', 'test', '--report', '/tmp/r.json']);
  });

  test('listing asks for --list --json and ignores target and dry run', () => {
    const line = commandLine(path.join(folder, 'workflow.loom.cs'), 'loom', { list: true, target: 'x', dryRun: true });
    assert.deepStrictEqual(line.args, ['run', 'workflow.loom.cs', '--', '--list', '--json']);
  });

  test('a plan asks for --dry-run --json for every target given', () => {
    const line = commandLine(path.join(folder, 'ci.loom.json'), 'loom', { plan: ['build', 'test (linux)'] });
    assert.deepStrictEqual(line.args, ['run', 'ci.loom.json', '--dry-run', '--json', '--target', 'build', '--target', 'test (linux)']);
  });

  test('a file that is not a workflow is an error', () => {
    assert.throws(() => commandLine('build.cs', 'loom'), /Not a Loom workflow/);
  });
});
