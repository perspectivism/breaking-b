import type { Schemas } from '../api/api';
import { dollars, scenarioName, shown } from './view';

export type Step = Schemas['StepBody'];
type Value = Schemas['ValueBody'];

/** A number in an equation: where it stands in the full steps, and how it is written. */
export interface NumberToken {
  readonly step: Step;
  readonly index: number;
  readonly value: Value;
  readonly text: string;
  /** Worked out, or shown with its source, in an equation above: plain text here. */
  readonly derived: boolean;
}

/** A piece of an equation: a number, or what stands between two. */
export type Token = NumberToken | string;

/** One change to the amount, as one equation: the steps that lead to it, written together. */
export interface Equation {
  readonly step: Step;
  readonly name: string;
  readonly tokens: readonly Token[];
  /** The same equation in words. */
  readonly words: string;
  readonly result: string;
  /** The result is written to four decimals, not in full. */
  readonly cut: boolean;
}

/** The equations of one deductible case, or those before the cases part. */
export interface Part {
  readonly case: string | null;
  readonly title: string;
  readonly equations: readonly Equation[];
}

const patientName = 'Estimated patient responsibility';
const medicareName = 'Estimated Medicare payment';
/** The most numbers one equation holds before it is split in two. */
const most = 6;

const signs: Readonly<Partial<Record<string, string>>> = {
  add: '+',
  subtract: '−',
  multiply: '×',
  divide: '÷',
};

/** A decimal string without trailing zeros, so "80.00" and "80" compare as equal. */
function plain(value: string): string {
  const text = value.includes('.') ? value.replace(/0+$/, '').replace(/\.$/, '') : value;
  return text === '-0' ? '0' : text;
}

/** An amount in dollars to at most four decimals, half up; anything else as the steps write it. */
export function brief(value: Value): { text: string; cut: boolean } {
  const match = /^(-?)(\d+)\.(\d{4})(\d+)$/.exec(value.value);
  if (value.format !== 'dollars' || !match || /^0+$/.test(match[4])) {
    return { text: shown(value), cut: false };
  }
  let digits = BigInt(match[2] + match[3]);
  if (match[4] >= '5') {
    digits += 1n;
  }
  const all = String(digits).padStart(5, '0');
  return { text: dollars(`${match[1]}${all.slice(0, -4)}.${all.slice(-4)}`), cut: true };
}

/** A step without the parts that change nothing: times 1, plus 0, minus 0, and a limit that was not reached. */
interface Working {
  readonly step: Step;
  readonly operation: string;
  readonly inputs: readonly number[];
}

function working(step: Step): Working {
  const values = step.inputs.map((i) => plain(i.value));
  const all = step.inputs.map((_, i) => i);
  const kept = (drop: (value: string, index: number) => boolean) => {
    const left = all.filter((i) => !drop(values[i] ?? '', i));
    return left.length === 0 ? all.slice(0, 1) : left;
  };
  let inputs: readonly number[] = all;
  switch (step.operation) {
    case 'multiply':
      inputs = kept((v) => v === '1');
      break;
    case 'divide':
      inputs = kept((v, i) => i > 0 && v === '1');
      break;
    case 'add':
      inputs = kept((v) => v === '0');
      break;
    case 'subtract':
      inputs = kept((v, i) => i > 0 && v === '0');
      break;
    case 'lesserOf':
    case 'greaterOf':
      // How much of the deductible the line takes is what a reader looks for, whichever is less.
      if (step.result.name !== 'Deductible applied' && values[0] === plain(step.result.value)) {
        inputs = [0];
      }
      break;
    default:
      inputs = all.slice(0, 1);
  }
  return { step, operation: inputs.length === 1 ? 'take' : step.operation, inputs };
}

/**
 * The math a reader wants (EXP-01): one equation for each change to the amount, in order, with the steps that lead to it
 * written together, and without the steps that change nothing. Every step stays one click away, in full.
 */
export function shortMath(trace: readonly Step[]): Part[] {
  const steps = new Map(trace.map((s) => [Number(s.step), working(s)]));
  const from = (step: Step, index: number): Working | null => {
    const source = step.inputs[index]?.source;
    // Another line's step is a number given, as its own math has it.
    return source.kind === 'step' && !source.line ? (steps.get(Number(source.step)) ?? null) : null;
  };
  const zero = (w: Working) => plain(w.step.result.value) === '0' && w.operation === 'multiply';
  /** Whether a step only passes a number on. */
  const passes = (w: Working) =>
    w.operation === 'take' &&
    plain(w.step.inputs[w.inputs[0]]?.value ?? '') === plain(w.step.result.value);
  /** Where a number really comes from: past the steps that only pass it on. */
  const origin = (
    step: Step,
    index: number,
  ): { step: Step; index: number; made: Working | null } => {
    const made = from(step, index);
    return made && passes(made) ? origin(made.step, made.inputs[0]) : { step, index, made };
  };

  const users = new Map<Working, Working[]>();
  for (const w of steps.values()) {
    if (passes(w)) {
      continue;
    }
    for (const i of w.inputs) {
      const made = origin(w.step, i).made;
      if (made) {
        users.set(made, [...(users.get(made) ?? []), w]);
      }
    }
  }

  const numbers = (w: Working): number =>
    w.inputs.reduce((n, i) => {
      const made = origin(w.step, i).made;
      return n + (made && inlined(made) ? numbers(made) : 1);
    }, 0);
  /** Whether a step is written inside the equation that uses it: never one rounded to cents, which is an amount. */
  const inlined = (w: Working): boolean => {
    const by = users.get(w) ?? [];
    const user = by[0] as Working | undefined;
    return (
      by.length === 1 &&
      user !== undefined &&
      !w.step.roundedToCents &&
      (w.step.case ?? null) === (user.step.case ?? null) &&
      (user.operation === 'take' || (w.step.rule === user.step.rule && numbers(w) < most))
    );
  };

  /** The numbers already written with their source: written again, they are plain text. */
  const sourced = new Set<string>();
  const once = (step: Step, index: number): boolean => {
    const k = `${String(step.step)}|${String(index)}`;
    const again = sourced.has(k);
    sourced.add(k);
    return again;
  };

  const expand = (w: Working, words: boolean): Token[] => {
    const out: Token[] = [];
    if (w.operation === 'lesserOf' || w.operation === 'greaterOf') {
      out.push(w.operation === 'lesserOf' ? 'lesser of ' : 'greater of ');
    }
    w.inputs.forEach((i, position) => {
      if (position > 0) {
        out.push(` ${signs[w.operation] ?? 'and'} `);
      }
      const { step, index, made } = origin(w.step, i);
      if (made && inlined(made)) {
        const inner = expand(made, words);
        // Written inside a product, a quotient or after a minus, a sum or a limit needs its brackets.
        const loose = ['add', 'subtract', 'lesserOf', 'greaterOf'].includes(made.operation);
        const tight =
          ['multiply', 'divide', 'lesserOf', 'greaterOf'].includes(w.operation) ||
          (w.operation === 'subtract' && position > 0);
        const divisor = w.operation === 'divide' && position > 0 && made.operation !== 'take';
        out.push(...((loose && tight) || divisor ? ['(', ...inner, ')'] : inner));
        return;
      }
      const value = step.inputs[index];
      out.push(
        words
          ? value.name
          : {
              step,
              index,
              value,
              text: brief(value).text,
              derived: made !== null || once(step, index),
            },
      );
    });
    return out;
  };

  const equation = (w: Working): Equation => {
    const result = brief(w.step.result);
    // A step that only rounds the one before it keeps that one's name, which says what was worked out.
    const inner = w.operation === 'take' ? origin(w.step, w.inputs[0]).made : null;
    const name = inner && inlined(inner) ? inner.step.result.name : w.step.result.name;
    return {
      step: w.step,
      name,
      tokens: expand(w, false),
      words: expand(w, true)
        .map((t) => (typeof t === 'string' ? t : t.text))
        .join(''),
      result: result.text,
      cut: result.cut,
    };
  };

  const parts: Part[] = [];
  for (const c of [...new Set(trace.map((s) => s.case ?? null))]) {
    const own = trace.filter((s) => (s.case ?? null) === c);
    const equations = own
      .map((s) => steps.get(Number(s.step)))
      .filter((w) => w !== undefined)
      .filter(
        (w) =>
          !passes(w) &&
          !zero(w) &&
          !inlined(w) &&
          // What is left of the deductible matters to the next line; this one's amounts do not use it.
          !(w.step.result.name === 'Remaining deductible' && !users.has(w)),
      )
      .map(equation);
    const last = own.at(-1);
    if (equations.length === 0 && c === null && last) {
      // A published amount used as it is: one number, with its source.
      const at = origin(last, working(last).inputs[0]);
      const value = at.step.inputs[at.index];
      equations.push({
        step: last,
        name: last.result.name,
        tokens: [{ ...at, value, text: brief(value).text, derived: once(at.step, at.index) }],
        words: value.name,
        result: brief(last.result).text,
        cut: false,
      });
    }
    parts.push({ case: c, title: title(c, own), equations });
  }
  return parts;
}

/** What a part comes to: who pays what, in the deductible case it is for. */
function title(c: string | null, steps: readonly Step[]): string {
  const amount = (name: string) => steps.filter((s) => s.result.name === name).at(-1)?.result.value;
  const patient = amount(patientName);
  const medicare = amount(medicareName);
  const pays = [
    patient !== undefined && `the patient pays ${dollars(patient)}`,
    medicare !== undefined && `Medicare pays ${dollars(medicare)}`,
  ].filter((t) => t !== false);
  if (c === null) {
    const text = pays.join(' and ');
    return text ? text.charAt(0).toUpperCase() + text.slice(1) : 'The amount Medicare allows';
  }
  return pays.length > 0 ? `${scenarioName(c)}, ${pays.join(' and ')}` : scenarioName(c);
}
