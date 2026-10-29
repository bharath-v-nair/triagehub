// Typed view of the generated contract (schema.d.ts, from docs/api/openapi-phase-1.yaml by `npm run api:generate`).
import type { components, paths } from './schema';

export type Schemas = components['schemas'];
export type Session = Schemas['Session'];

/** Paths that take a POST: the commands the outbox can queue. */
export type CommandPath = {
  [P in keyof paths]: paths[P] extends { post: { requestBody?: unknown } } ? P : never;
}[keyof paths];

export type CommandBody<P extends CommandPath> = paths[P]['post'] extends {
  requestBody?: { content: { 'application/json': infer B } };
}
  ? B
  : never;

type PathParamNames<P extends string> = P extends `${string}{${infer N}}${infer Rest}`
  ? N | PathParamNames<Rest>
  : never;
export type PathParams<P extends string> = Record<PathParamNames<P>, string>;

/** Fills `{name}` segments, escaping each value. */
export function fillPath<P extends string>(template: P, params: PathParams<P>): string {
  return template.replace(/\{(\w+)\}/g, (_, name: string) => {
    const value = (params as Record<string, string>)[name];
    if (value === undefined) throw new Error(`Missing path parameter ${name}`);
    return encodeURIComponent(value);
  });
}

export const API_BASE = '/api/v1';
