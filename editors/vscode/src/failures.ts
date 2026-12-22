import { WorkflowKind } from './workflows';

/** A failed step, from the `failures` of a run report (`--report`, version 1). */
export interface Failure {
  target: string;
  step: string;
  message: string;
}

export function parseReportFailures(text: string): Failure[] {
  const report = JSON.parse(text) as { version?: unknown; failures?: unknown };
  if (report?.version !== 1 || !Array.isArray(report.failures)) {
    return [];
  }
  return report.failures
    .filter((f): f is Failure => typeof f?.target === 'string' && typeof f?.step === 'string')
    .map((f) => ({ target: f.target, step: f.step, message: typeof f.message === 'string' ? f.message : 'Failed.' }));
}

/** Where a failure is reported in the workflow file: zero-based line, and the columns to underline. */
export interface Location {
  line: number;
  start: number;
  end: number;
}

/**
 * Finds the line that defines a failed step, as well as it can from the text: the step's name as a
 * string literal (after its target, in a JSON project), else the target's name, else the first line.
 * A step named at runtime, such as one from ForEach, falls back to its target.
 */
export function locateFailure(kind: WorkflowKind, text: string, failure: Failure): Location {
  const targetAt =
    kind === 'json'
      ? indexOfJsonKey(text, failure.target, Math.max(0, indexOfJsonKey(text, 'targets', 0)))
      : indexOfLiteral(text, failure.target, 0);
  const from = kind === 'json' && targetAt >= 0 ? targetAt : 0;
  let stepAt = indexOfLiteral(text, failure.step, from);
  if (stepAt < 0) {
    stepAt = indexOfLiteralWithVariables(text, failure.step, from);
  }
  const found = stepAt >= 0 ? stepAt : targetAt;
  return found >= 0 ? lineAround(text, found) : lineAround(text, 0);
}

/** A string literal as JSON and C# both write it (for the characters a step name normally has). */
function literal(value: string): string {
  return JSON.stringify(value);
}

function indexOfLiteral(text: string, value: string, from: number): number {
  return text.indexOf(literal(value), from);
}

/**
 * The report has a step's name with its variables expanded ("Deploy to staging"), while the file
 * has "Deploy to $(environment)". Finds the first string literal with $(...) in it that matches.
 */
function indexOfLiteralWithVariables(text: string, name: string, from: number): number {
  const literals = /"((?:[^"\\\r\n]|\\.)*\$\((?:[^"\\\r\n]|\\.)*)"/g;
  literals.lastIndex = from;
  for (let match = literals.exec(text); match !== null; match = literals.exec(text)) {
    const pattern = match[1]
      .split(/\$\([^)]*\)/)
      .map((part) => escapeRegExp(unescapeLiteral(part)))
      .join('.*?');
    if (new RegExp(`^${pattern}$`, 's').test(name)) {
      return match.index;
    }
  }
  return -1;
}

function unescapeLiteral(value: string): string {
  try {
    return JSON.parse(`"${value}"`) as string;
  } catch {
    return value;
  }
}

function indexOfJsonKey(text: string, key: string, from: number): number {
  const pattern = new RegExp(`${escapeRegExp(literal(key))}\\s*:`, 'g');
  pattern.lastIndex = from;
  return pattern.exec(text)?.index ?? -1;
}

function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function lineAround(text: string, index: number): Location {
  const lineStart = index === 0 ? 0 : text.lastIndexOf('\n', index - 1) + 1;
  const lineEndAt = text.indexOf('\n', index);
  const lineText = text.slice(lineStart, lineEndAt < 0 ? text.length : lineEndAt).replace(/\r$/, '');
  const line = countNewlines(text, lineStart);
  const start = lineText.length - lineText.trimStart().length;
  return { line, start, end: Math.max(start + 1, lineText.trimEnd().length) };
}

function countNewlines(text: string, before: number): number {
  let count = 0;
  for (let i = text.indexOf('\n'); i >= 0 && i < before; i = text.indexOf('\n', i + 1)) {
    count++;
  }
  return count;
}
