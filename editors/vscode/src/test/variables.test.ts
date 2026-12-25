import * as assert from 'node:assert';
import { parseListing } from '../listing';
import { parsePlan, variableAt, variableHover } from '../variables';

// The shape `--dry-run --json` writes (see WorkflowDryRun.cs).
const plan = parsePlan(
  JSON.stringify({
    version: 1,
    targets: [
      { name: 'api', status: 'runs', steps: [{ name: 'Version', task: 'git-version', sets: ['build_version', 'build_tag'] }], finally: [] },
      {
        name: 'web',
        status: 'conditionNotMet',
        steps: [
          { name: 'Work it out', task: null, sets: [] },
          { name: 'exec', task: 'exec', sets: ['Build_Version'] },
        ],
        finally: [{ name: 'Tidy', task: 'exec', sets: ['tidied'] }],
      },
    ],
    finally: [{ name: 'Report', task: 'http-request', sets: ['status'] }],
  }),
);

const listing = parseListing(
  JSON.stringify({
    version: 1,
    targets: [],
    parameters: [
      { name: 'api_key', description: 'Key for *nuget.org*', required: true, secret: true, default: null, fromEnvironment: 'NUGET_KEY' },
      { name: 'region', description: null, required: false, secret: false, default: 'eu', fromEnvironment: null },
    ],
  }),
);

suite('variables', () => {
  test('variableAt finds the reference the column is in', () => {
    const line = 'Tag = "$(app):$(build_version)"';
    assert.deepStrictEqual(variableAt(line, 7), { name: 'app', start: 7, end: 13 });
    assert.deepStrictEqual(variableAt(line, 12), { name: 'app', start: 7, end: 13 });
    assert.strictEqual(variableAt(line, 13), undefined);
    assert.strictEqual(variableAt(line, 20)?.name, 'build_version');
    assert.strictEqual(variableAt(line, 0), undefined);
  });

  test('variableAt ignores an escaped reference', () => {
    assert.strictEqual(variableAt('"$$(MSBuildProjectName)"', 5), undefined);
  });

  test('the hover names the step that sets a variable, its task and its target', () => {
    assert.strictEqual(
      variableHover('build_tag', listing, plan),
      '**`$(build_tag)`**\n\nSet by `Version` (`git-version`) in target `api`',
    );
    assert.match(variableHover('tidied', listing, plan)!, /Set by `Tidy` \(`exec`\) in target `web`$/);
    assert.match(variableHover('status', listing, plan)!, /Set by `Report` \(`http-request`\) in the workflow's finally steps$/);
  });

  test('the hover lists every step that sets it, ignoring case, in skipped targets too', () => {
    assert.strictEqual(
      variableHover('BUILD_VERSION', listing, plan),
      '**`$(BUILD_VERSION)`**\n\nSet by 2 steps:\n\n- `Version` (`git-version`) in target `api`\n- `exec` in target `web`',
    );
    const many = parsePlan(
      JSON.stringify({ version: 1, targets: [{ name: 't', steps: Array.from({ length: 12 }, (_, i) => ({ name: `s${i}`, task: 'exec', sets: ['x'] })) }] }),
    );
    assert.match(variableHover('x', listing, many)!, /`s9` \(`exec`\) in target `t`\n- and 2 more$/);
  });

  test('the hover describes a parameter, even without a plan', () => {
    assert.strictEqual(
      variableHover('api_key', listing, undefined),
      '**`$(api_key)`**\n\nParameter: Key for \\*nuget\\.org\\* (required, secret, or environment variable `NUGET_KEY`)',
    );
    assert.strictEqual(variableHover('region', listing, plan), '**`$(region)`**\n\nParameter (optional, default `eu`)');
  });

  test('there is no hover for a variable nothing is known about', () => {
    assert.strictEqual(variableHover('configuration', listing, plan), undefined);
  });

  test('parsePlan rejects another version of the format', () => {
    assert.throws(() => parsePlan('{"version":2,"targets":[]}'), /unknown format \(version 2\)/);
  });
});
