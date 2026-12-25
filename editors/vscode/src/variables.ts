import { WorkflowListing } from './listing';

/** What the extension reads from `--dry-run --json` (version 1): the steps, and the variables each sets. */
export interface WorkflowPlan {
  steps: PlannedStep[];
}

export interface PlannedStep {
  /** The target it's in; undefined for the workflow's own finally steps. */
  target: string | undefined;
  name: string;
  /** Null for an inline C# step, which can't say what it sets. */
  task: string | null;
  sets: string[];
}

interface StepJson {
  name: string;
  task?: string | null;
  sets?: string[];
}

export function parsePlan(text: string): WorkflowPlan {
  const plan = JSON.parse(text) as {
    version?: unknown;
    targets?: { name: string; steps?: StepJson[]; finally?: StepJson[] }[];
    finally?: StepJson[];
  } | null;
  if (plan?.version !== 1 || !Array.isArray(plan.targets)) {
    throw new Error(`The dry run has an unknown format (version ${String(plan?.version)}).`);
  }

  const read = (target: string | undefined, steps: StepJson[] | undefined): PlannedStep[] =>
    (steps ?? []).map((step) => ({ target, name: step.name, task: step.task ?? null, sets: step.sets ?? [] }));
  return {
    steps: [...plan.targets.flatMap((t) => [...read(t.name, t.steps), ...read(t.name, t.finally)]), ...read(undefined, plan.finally)],
  };
}

export interface VariableReference {
  name: string;
  /** The columns of the whole `$(name)`. */
  start: number;
  end: number;
}

/** The `$(name)` at a column of a line, if there is one. `$$(name)` is that text itself, not a variable. */
export function variableAt(line: string, column: number): VariableReference | undefined {
  // As VariableExpander.cs reads them.
  for (const match of line.matchAll(/\$(\$?)\(([^)]+)\)/g)) {
    const end = match.index + match[0].length;
    if (column >= match.index && column < end) {
      return match[1] === '' ? { name: match[2], start: match.index, end } : undefined;
    }
  }
  return undefined;
}

const mostSteps = 10;

/**
 * Hover text, in markdown, for a variable: the steps that set it, and the parameter it is. Undefined when
 * neither is known, as for one that the workflow declares or only an inline step sets.
 */
export function variableHover(name: string, listing: WorkflowListing, plan: WorkflowPlan | undefined): string | undefined {
  const same = (other: string) => other.toLowerCase() === name.toLowerCase();
  const paragraphs: string[] = [];

  const parameter = listing.parameters.find((p) => same(p.name));
  if (parameter !== undefined) {
    const notes = [parameter.required ? 'required' : 'optional'];
    if (parameter.secret) {
      notes.push('secret');
    }
    if (parameter.default) {
      notes.push(`default ${code(parameter.default)}`);
    }
    if (parameter.fromEnvironment !== null) {
      notes.push(`or environment variable ${code(parameter.fromEnvironment)}`);
    }
    const description = parameter.description === null ? '' : `: ${plain(parameter.description)}`;
    paragraphs.push(`Parameter${description} (${notes.join(', ')})`);
  }

  const setters = plan?.steps.filter((step) => step.sets.some(same)) ?? [];
  if (setters.length === 1) {
    paragraphs.push(`Set by ${describe(setters[0])}`);
  } else if (setters.length > 1) {
    const lines = setters.slice(0, mostSteps).map((step) => `- ${describe(step)}`);
    if (setters.length > mostSteps) {
      lines.push(`- and ${setters.length - mostSteps} more`);
    }
    paragraphs.push(`Set by ${setters.length} steps:\n\n${lines.join('\n')}`);
  }

  return paragraphs.length === 0 ? undefined : [`**${code(`$(${name})`)}**`, ...paragraphs].join('\n\n');
}

function describe(step: PlannedStep): string {
  const task = step.task === null || step.task === step.name ? '' : ` (${code(step.task)})`;
  return `${code(step.name)}${task} ${step.target === undefined ? "in the workflow's finally steps" : `in target ${code(step.target)}`}`;
}

/** A code span. Markdown has no escape for a backtick in one, and names hardly ever have any. */
function code(text: string): string {
  return `\`${text.replace(/`/g, "'").replace(/\s+/g, ' ')}\``;
}

function plain(text: string): string {
  return text.replace(/[\\`*_{}[\]()#+\-.!|<>~&]/g, '\\$&').replace(/\s+/g, ' ');
}
