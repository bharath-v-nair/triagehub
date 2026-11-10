import { Pipe, type PipeTransform } from '@angular/core';
import { answer, label, labels } from './labels';

/**
 * `{{ code | thLabel }}` or `{{ codes | thLabel }}`: stored codes as the clinician's words (see labels.ts).
 * `{{ sex | thLabel: 'sex' }}`: the answer to one choice question of the form.
 */
@Pipe({ name: 'thLabel' })
export class LabelPipe implements PipeTransform {
  transform(
    value: string | readonly (string | null | undefined)[] | null | undefined,
    question?: string,
  ): string {
    if (Array.isArray(value)) return labels(value);
    const code = value as string | null | undefined;
    return question ? answer(question, code) : label(code);
  }
}
