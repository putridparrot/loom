import * as assert from 'node:assert';
import { locateFailure, parseReportFailures } from '../failures';

const json = [
  '{',
  '  "variables": { "build": "x" },',
  '  "targets": {',
  '    "build": {',
  '      "steps": [',
  '        { "task": "exec", "displayName": "compile", "inputs": { "command": "dotnet" } }',
  '      ]',
  '    },',
  '    "test": { "steps": [ { "task": "dotnet-test" } ] }',
  '  }',
  '}',
].join('\r\n');

const csharp = [
  'return await new Workflow("demo")',
  '    .Target("build", t => t',
  '        .Step("Compile", new DotNetBuildTask { Project = "app.csproj" }))',
  '    .Target("test", t => t',
  '        .ForEach(projects, p => $"Test {p}", p => new DotNetTestTask { Project = p }))',
  '    .RunAsync(args);',
].join('\n');

suite('failures', () => {
  test('parseReportFailures reads the failures of a version 1 report', () => {
    const report = JSON.stringify({
      version: 1,
      failures: [{ target: 'build', step: 'compile', message: "Step 'compile': 'dotnet' exited with code 1." }],
    });
    assert.deepStrictEqual(parseReportFailures(report), [
      { target: 'build', step: 'compile', message: "Step 'compile': 'dotnet' exited with code 1." },
    ]);
  });

  test('parseReportFailures ignores another version of the report', () => {
    assert.deepStrictEqual(parseReportFailures('{"version":2,"failures":[{"target":"a","step":"b"}]}'), []);
  });

  test('a JSON step is found by its display name, under its target', () => {
    const at = locateFailure('json', json, { target: 'build', step: 'compile', message: '' });
    assert.deepStrictEqual(at, { line: 5, start: 8, end: 87 });
  });

  test('a JSON step without a display name is found by its task name', () => {
    const at = locateFailure('json', json, { target: 'test', step: 'dotnet-test', message: '' });
    assert.strictEqual(at.line, 8);
  });

  test('a JSON target is found under "targets", not as a variable with the same name', () => {
    const at = locateFailure('json', json, { target: 'build', step: 'not in the file', message: '' });
    assert.strictEqual(at.line, 3);
  });

  test('a C# step is found by its name', () => {
    const at = locateFailure('csharp', csharp, { target: 'build', step: 'Compile', message: '' });
    assert.deepStrictEqual(at, { line: 2, start: 8, end: 73 });
  });

  test('a step whose name uses variables is found from its expanded name', () => {
    const text = [
      '{ "targets": {',
      '  "deploy": { "steps": [',
      '    { "task": "exec", "displayName": "Prepare $(region)" },',
      '    { "task": "exec", "displayName": "Deploy to $(environment) in $(region)" }',
      '  ] }',
      '} }',
    ].join('\n');
    const at = locateFailure('json', text, { target: 'deploy', step: 'Deploy to staging in eu-west', message: '' });
    assert.strictEqual(at.line, 3);
  });

  test('a C# step named at runtime falls back to its target', () => {
    const at = locateFailure('csharp', csharp, { target: 'test', step: 'Test tests/A.csproj', message: '' });
    assert.strictEqual(at.line, 3);
  });

  test('a failure that matches nothing goes on the first line', () => {
    const at = locateFailure('csharp', '\n// workflow\n', { target: 'x', step: 'y', message: '' });
    assert.deepStrictEqual(at, { line: 0, start: 0, end: 1 });
  });
});
