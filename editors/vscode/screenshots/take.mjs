// Takes the Marketplace screenshots in media/: opens VS Code with the extension and
// screenshots/workspace, drives it (src/screenshots/drive.ts), and captures the window.
// Windows only. Needs a built loom: LOOM_PATH, else the Debug build of src/Loom.Cli.
//   npm run screenshots
import { runTests } from '@vscode/test-electron';
import { existsSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const extension = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repository = resolve(extension, '..', '..');
const loomPath = process.env.LOOM_PATH ?? join(repository, 'src', 'Loom.Cli', 'bin', 'Debug', 'net10.0', 'loom.exe');
if (!existsSync(loomPath)) {
  throw new Error(`No loom at ${loomPath}. Build src/Loom.Cli, or set LOOM_PATH.`);
}

// A fresh profile, set up for clean screenshots.
const userData = join(tmpdir(), 'loom-screenshots-profile');
rmSync(userData, { recursive: true, force: true });
mkdirSync(join(userData, 'User'), { recursive: true });
writeFileSync(
  join(userData, 'User', 'settings.json'),
  JSON.stringify(
    {
      'workbench.colorTheme': 'Default Dark Modern',
      'workbench.startupEditor': 'none',
      'workbench.tips.enabled': false,
      'workbench.layoutControl.enabled': false,
      'workbench.secondarySideBar.defaultVisibility': 'hidden',
      'window.commandCenter': false,
      'window.title': '${activeEditorShort} - Loom Runner',
      'editor.minimap.enabled': false,
      'editor.fontSize': 14,
      'editor.hover.delay': 100,
      'breadcrumbs.enabled': false,
      'chat.disableAIFeatures': true,
      'git.enabled': false,
      'telemetry.telemetryLevel': 'off',
      'update.mode': 'none',
      'extensions.ignoreRecommendations': true,
      'security.workspace.trust.enabled': false,
      'loom.path': loomPath,
    },
    null,
    2,
  ),
);

const media = join(extension, 'media');
mkdirSync(media, { recursive: true });

await runTests({
  extensionDevelopmentPath: extension,
  extensionTestsPath: join(extension, 'out', 'screenshots', 'drive.js'),
  // An empty extensions folder: only this extension is loaded, and no notification says others are disabled.
  launchArgs: [join(extension, 'screenshots', 'workspace'), '--user-data-dir', userData, '--extensions-dir', join(userData, 'extensions')],
  extensionTestsEnv: {
    LOOM_SCREENSHOTS: media,
    LOOM_CAPTURE: join(extension, 'screenshots', 'capture-window.ps1'),
  },
});
