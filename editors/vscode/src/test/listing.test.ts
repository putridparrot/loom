import * as assert from 'node:assert';
import { canRunHook, hookTooltip, parseListing, targetTooltip } from '../listing';

// The shape `--list --json` writes (see WorkflowListJson.cs).
const sample = JSON.stringify({
  version: 1,
  workflow: 'demo',
  defaultTarget: 'all',
  targets: [
    { name: 'build', description: 'Compile', default: false, dependsOn: [], requires: [] },
    { name: 'deploy', description: null, default: false, dependsOn: ['build'], requires: ['token'] },
    { name: 'all', description: 'Everything', default: true, dependsOn: ['build'], requires: [] },
  ],
  parameters: [
    { name: 'environment', description: null, required: true, requiredBy: [], secret: false, default: null, fromEnvironment: null },
    { name: 'token', description: 'Deploy token', required: true, requiredBy: ['deploy'], secret: true, default: null, fromEnvironment: 'TOKEN' },
    { name: 'region', description: null, required: false, requiredBy: [], secret: false, default: 'eu', fromEnvironment: null },
  ],
});

suite('listing', () => {
  test('parseListing reads targets and parameters', () => {
    const listing = parseListing(sample);
    assert.strictEqual(listing.workflow, 'demo');
    assert.strictEqual(listing.defaultTarget, 'all');
    assert.deepStrictEqual(
      listing.targets.map((t) => t.name),
      ['build', 'deploy', 'all'],
    );
    assert.deepStrictEqual(listing.targets[1].dependsOn, ['build']);
    assert.strictEqual(listing.parameters[1].secret, true);
  });

  test('parseListing rejects text that is not JSON', () => {
    assert.throws(() => parseListing('Build failed.\nerror CS1002'), /isn't JSON: Build failed\./);
  });

  test('parseListing rejects another version of the format', () => {
    assert.throws(() => parseListing('{"version":2,"targets":[]}'), /unknown format \(version 2\)/);
  });

  test('parseListing reads git hooks, and allows a Loom that has none', () => {
    assert.deepStrictEqual(parseListing(sample).hooks, []);
    const [hook] = parseListing('{"version":1,"targets":[],"hooks":[{"name":"pre-commit","targets":["lint","test"]}]}').hooks;
    assert.strictEqual(hookTooltip(hook), 'Git hook: pre-commit\nTargets: lint, test\nRuns the targets the staged files affect.');
    assert.ok(canRunHook(hook));
    assert.ok(!canRunHook({ name: 'commit-msg', targets: ['message'] }));
  });

  test('the tooltip shows the description, dependencies and needed parameters', () => {
    const listing = parseListing(sample);
    assert.strictEqual(
      targetTooltip(listing.targets[1], listing),
      'deploy\nDepends on: build\nNeeds: environment, token',
    );
    assert.strictEqual(
      targetTooltip(listing.targets[2], listing),
      'Everything\nDefault target.\nDepends on: build\nNeeds: environment',
    );
  });
});
