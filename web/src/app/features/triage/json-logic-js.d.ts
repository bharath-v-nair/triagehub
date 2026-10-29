// json-logic-js ships no types; the evaluator only needs it as the global it calls.
declare module 'json-logic-js' {
  const jsonLogic: unknown;
  export default jsonLogic;
}
