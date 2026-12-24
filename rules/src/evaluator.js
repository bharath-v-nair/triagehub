/*
 * TriageHub rule evaluator (ADR 0007, ADR 0015 B1). This one file runs unchanged in the browser and in .NET through Jint,
 * next to json-logic-js (global `jsonLogic`). The rule version and the inputs arrive as JSON strings and the result
 * leaves as one, so both hosts see the same null semantics and produce the same bytes.
 */
(function (root) {
  "use strict";

  var ALLOWED = ["and", "or", "!", "===", "!==", "<", "<=", ">", ">=", "in", "+", "*", "var"];
  var ORDERING = ["<", "<=", ">", ">="];
  var BOOLEAN = ["and", "or", "!", "===", "!==", "<", "<=", ">", ">=", "in"];
  var EFFECTS = ["zone", "screen", "alert"];
  var ZONES = ["red", "yellow", "green"];
  var DERIVED = { ageYears: "number" };

  /** Step 1.4b: a missing age uses the adult limits, so "age is null or an adult" may open an adult rule (never any other null test). */
  var AGE_NULL = JSON.stringify({ "===": [{ "var": "ageMonths" }, null] });
  var ADULT_BAND = JSON.stringify({ "and": [{ "!==": [{ "var": "ageMonths" }, null] }, { ">=": [{ "var": "ageMonths" }, 216] }] });

  function isObject(x) { return x !== null && typeof x === "object" && !Array.isArray(x); }
  function opOf(node) { var keys = Object.keys(node); return keys.length === 1 ? keys[0] : null; }
  function operands(node, op) { var a = node[op]; return Array.isArray(a) ? a : [a]; }
  function isVar(node) { return isObject(node) && opOf(node) === "var"; }
  function varName(node) { return node["var"]; }
  function has(list, x) { return list.indexOf(x) !== -1; }

  /** The variable X of a null guard {"!==": [{"var": X}, null]}, else null. */
  function guardedVar(node) {
    if (!isObject(node) || opOf(node) !== "!==") return null;
    var a = operands(node, "!==");
    return a.length === 2 && isVar(a[0]) && a[1] === null ? varName(a[0]) : null;
  }

  /** Vars a true conjunct proves non-null: a null guard, or the guards of a nested and. */
  function guardsProvided(node) {
    var g = guardedVar(node);
    if (g !== null) return [g];
    if (!isObject(node) || opOf(node) !== "and") return [];
    return operands(node, "and").reduce(function (all, a) { return all.concat(guardsProvided(a)); }, []);
  }

  /** Vars used anywhere below a node. */
  function varsIn(node, out) {
    if (Array.isArray(node)) { node.forEach(function (n) { varsIn(n, out); }); return out; }
    if (!isObject(node)) return out;
    if (isVar(node)) { out.push(varName(node)); return out; }
    var op = opOf(node);
    if (op !== null) varsIn(node[op], out);
    return out;
  }

  function kind(spec) {
    if (Array.isArray(spec)) return "enum";
    return isObject(spec) ? spec.type : spec;
  }

  /**
   * An answer that means "not known" ({"type": "enum", "values": [...], "unknown": ["not_assessed"]}): accepted and kept
   * in the record, but read as missing (null), so it can only make a suggestion incomplete (ADR 0015 B1; step R1).
   */
  function unknownValues(spec) { return isObject(spec) && spec.type === "enum" && Array.isArray(spec.unknown) ? spec.unknown : []; }
  function isLiteral(x) { return typeof x === "string" || typeof x === "number" || typeof x === "boolean"; }

  /**
   * Publish checks (ADR 0015 B1): only the restricted operators; known inputs; no truthiness tests; every ordering
   * comparison, numeric equality and arithmetic on `var X` sits inside an `and` that first checks X !== null.
   * Zone and screen conditions are strict (an alert never changes the zone, so it may test for a missing value): no `!`, no `=== null`, `!==` only as a null guard, equality only between a var and a
   * non-null literal, `in` only on a list input or a literal list, so no condition can hold because a value is missing.
   */
  function lintNode(node, guards, where, needBoolean, problems, known, strict) {
    if (Array.isArray(node)) { problems.push(where + ": a bare list is only allowed as the second operand of in"); return; }
    if (!isObject(node)) {
      if (needBoolean) problems.push(where + ": a literal used as a condition (truthiness)");
      return;
    }
    var op = opOf(node);
    if (op === null || !has(ALLOWED, op)) { problems.push(where + ": operator " + (op === null ? "(none)" : op) + " is not allowed"); return; }
    if (op === "var") {
      var name = node["var"];
      if (typeof name !== "string" || !Object.prototype.hasOwnProperty.call(known, name)) problems.push(where + ": unknown input " + JSON.stringify(name));
      if (needBoolean) problems.push(where + ": bare var " + name + " used as a condition (truthiness)");
      return;
    }
    if (needBoolean && !has(BOOLEAN, op)) problems.push(where + ": " + op + " used as a condition");
    var args = operands(node, op);
    var lintArgs = function (bool) { args.forEach(function (a) { lintNode(a, guards, where, bool, problems, known, strict); }); };
    var unguarded = function (expr) {
      varsIn(expr, []).forEach(function (v) {
        if (!has(guards, v)) problems.push(where + ": " + op + " on " + v + " without a preceding !== null guard");
      });
    };
    if (op === "and") {
      var scope = guards.slice();
      args.forEach(function (a) {
        lintNode(a, scope, where, true, problems, known, strict);
        scope = scope.concat(guardsProvided(a));
      });
    } else if (op === "or") {
      if (strict && args.length === 2 && JSON.stringify(args[0]) === AGE_NULL && JSON.stringify(args[1]) === ADULT_BAND) lintNode(args[1], guards, where, true, problems, known, strict);
      else lintArgs(true);
    } else if (op === "!") {
      if (strict) problems.push(where + ": ! is not allowed in a rule condition");
      if (args.length !== 1) problems.push(where + ": ! takes one operand");
      lintArgs(true);
    } else if (op === "in") {
      if (args.length !== 2) { problems.push(where + ": in takes two operands"); return; }
      var a = args[0], list = args[1];
      lintNode(a, guards, where, false, problems, known, strict);
      if (!Array.isArray(list)) lintNode(list, guards, where, false, problems, known, strict);
      var listOk = Array.isArray(list)
        ? list.every(function (x) { return typeof x === "string"; }) && isVar(a) && kind(known[a["var"]]) !== "list"
        : isVar(list) && kind(known[list["var"]]) === "list" && typeof a === "string";
      if (!listOk) problems.push(where + ": in needs a string and a list input, or an input and a list of strings");
      else if (Array.isArray(list)) list.forEach(function (x) { enumLiteral(known[a["var"]], x, where, problems); });
    } else {
      if (op !== "+" && op !== "*" && args.length !== 2) problems.push(where + ": " + op + " takes two operands");
      lintArgs(false);
      if (op === "===" || op === "!==") {
        var guard = op === "!==" && guardedVar(node) !== null;
        var pair = args.length === 2 && ((isVar(args[0]) && (isLiteral(args[1]) || args[1] === null)) || (isVar(args[1]) && (isLiteral(args[0]) || args[0] === null)));
        if (!pair) problems.push(where + ": " + op + " compares an input with one literal only");
        else if (args.length === 2) {
          var v = isVar(args[0]) ? args[0] : args[1], lit = isVar(args[0]) ? args[1] : args[0];
          enumLiteral(known[varName(v)], lit, where, problems);
        }
        if (strict && !guard && (op === "!==" || args.indexOf(null) !== -1)) problems.push(where + ": " + op + " can hold for a missing value; only {\"!==\": [var, null]} guards are allowed");
      }
      var numeric = args.some(function (x) { return typeof x === "number" || (isObject(x) && (opOf(x) === "+" || opOf(x) === "*")); });
      if (has(ORDERING, op) || op === "+" || op === "*" || ((op === "===" || op === "!==") && numeric)) unguarded(node[op]);
    }
  }

  /** A literal compared with a declared-values input must be one of its values: an "unknown" answer is null by then, so a rule on it could never fire. */
  function enumLiteral(spec, literal, where, problems) {
    if (!isObject(spec) || spec.type !== "enum" || literal === null) return;
    if (!has(spec.values || [], literal)) {
      problems.push(where + ": " + JSON.stringify(literal) + (has(unknownValues(spec), literal) ? " is read as missing; no rule may test it" : " is not a value of the input"));
    }
  }

  function lintDefinition(def) {
    var problems = [];
    if (!isObject(def) || !isObject(def.inputs) || !Array.isArray(def.rules) || !Array.isArray(def.requiredInputs)) {
      return ["rule version needs inputs, requiredInputs and rules"];
    }
    var known = {}, allNull = {};
    Object.keys(def.inputs).forEach(function (k) { known[k] = def.inputs[k]; allNull[k] = null; });
    Object.keys(DERIVED).forEach(function (k) { known[k] = DERIVED[k]; allNull[k] = null; });
    var ids = {};
    def.rules.forEach(function (rule, i) {
      var where = "rule " + (rule && rule.id ? rule.id : "#" + i);
      if (!rule || typeof rule.id !== "string" || ids[rule.id]) problems.push(where + ": missing or duplicate id");
      else ids[rule.id] = true;
      if (!has(EFFECTS, rule.effect)) problems.push(where + ": effect must be zone, screen or alert");
      if (rule.effect === "alert" ? rule.zone !== null : !has(ZONES, rule.zone)) problems.push(where + ": bad zone for effect " + rule.effect);
      if (typeof rule.label !== "string" || typeof rule.source !== "string") problems.push(where + ": needs a label and a source");
      var before = problems.length;
      var isAlert = rule.effect === "alert";
      lintNode(rule.condition, [], where, true, problems, known, !isAlert);
      if (!isAlert && problems.length === before && root.jsonLogic.apply(rule.condition, allNull) === true) problems.push(where + ": fires when every input is missing");
    });
    def.requiredInputs.forEach(function (req, i) {
      var where = "required input " + (req && req.id ? req.id : "#" + i);
      if (!req || typeof req.id !== "string" || !Array.isArray(req.anyOf) || req.anyOf.length === 0) { problems.push(where + ": needs id and anyOf"); return; }
      req.anyOf.forEach(function (name) { if (!Object.prototype.hasOwnProperty.call(def.inputs, name)) problems.push(where + ": unknown input " + name); });
      if (req.when !== undefined) lintNode(req.when, [], where, true, problems, known, false);
    });
    return problems;
  }

  /**
   * Types: a list of allowed strings, "boolean", "string", "list", {"type": "integer" | "number", "min", "max"}, or
   * {"type": "enum", "values": [...], "unknown": [...]}.
   */
  function hasType(value, spec) {
    if (Array.isArray(spec)) return has(spec, value);
    if (isObject(spec) && spec.type === "enum") return has(spec.values || [], value) || has(unknownValues(spec), value);
    if (isObject(spec)) {
      if (typeof value !== "number" || !isFinite(value)) return false;
      if (spec.type === "integer" && Math.floor(value) !== value) return false;
      return !(typeof spec.min === "number" && value < spec.min) && !(typeof spec.max === "number" && value > spec.max);
    }
    if (spec === "boolean") return typeof value === "boolean";
    if (spec === "list") return Array.isArray(value) && value.every(function (x) { return typeof x === "string"; });
    return typeof value === "string";
  }

  /** Items each list input may hold: the ones the rules test. Anything else is reported as invalid. */
  function listItems(def) {
    var items = {};
    (function walk(node) {
      if (Array.isArray(node)) { node.forEach(walk); return; }
      if (!isObject(node)) return;
      var op = opOf(node);
      if (op === "in" && typeof node["in"][0] === "string" && isVar(node["in"][1])) {
        var name = node["in"][1]["var"];
        (items[name] = items[name] || []).push(node["in"][0]);
      } else if (op !== null) walk(node[op]);
    })(def.rules.map(function (r) { return r.condition; }));
    return items;
  }

  /** Every declared input is present; absent, undefined and wrongly typed values become explicit null (ADR 0015 B1). */
  function normalise(def, raw) {
    var data = {};
    var invalid = [];
    var source = isObject(raw) ? raw : {};
    var items = listItems(def);
    Object.keys(def.inputs).forEach(function (name) {
      var value = Object.prototype.hasOwnProperty.call(source, name) ? source[name] : null;
      if (value === undefined) value = null;
      if (value !== null && !hasType(value, def.inputs[name])) { invalid.push(name); value = null; }
      if (has(unknownValues(def.inputs[name]), value)) value = null;
      if (Array.isArray(value)) {
        var allowed = items[name] || [];
        var known = value.filter(function (x) { return has(allowed, x); });
        if (known.length !== value.length) invalid.push(name);
        value = known;
      }
      data[name] = value;
    });
    data.ageYears = data.ageMonths === null ? null : Math.floor(data.ageMonths / 12);
    return { data: data, invalid: invalid };
  }

  function holds(logic, data) { return root.jsonLogic.apply(logic, data) === true; }

  /**
   * Highest zone wins; Black is never suggested. Yellow if any Yellow item fires, Green only when Green items alone fire,
   * no item → "incomplete"; a missing required input or an invalid value makes the result "incomplete" unless a Red or Yellow rule fires.
   */
  function linted(definitionJson) {
    var def = JSON.parse(definitionJson);
    var problems = lintDefinition(def);
    if (problems.length > 0) throw new Error("Rule version fails lint: " + problems.join("; "));
    return def;
  }

  function evaluate(definitionJson, inputsJson) {
    return JSON.stringify(run(linted(definitionJson), JSON.parse(inputsJson)));
  }

  // Many inputs against one version, for the golden cases: the version is linted once, not once per case.
  function evaluateAll(definitionJson, inputsListJson) {
    var def = linted(definitionJson);
    return JSON.stringify(JSON.parse(inputsListJson).map(function (inputs) { return run(def, inputs); }));
  }

  function run(def, inputs) {
    var input = normalise(def, inputs);
    var data = input.data;

    var missing = [];
    def.requiredInputs.forEach(function (req) {
      if (req.when !== undefined && !holds(req.when, data)) return;
      if (req.anyOf.every(function (name) { return data[name] === null; })) missing.push(req.id);
    });

    var fired = [], screen = [], alerts = [], zones = {};
    def.rules.forEach(function (rule) {
      if (!holds(rule.condition, data)) return;
      if (rule.effect === "zone") { fired.push(rule.id); zones[rule.zone] = true; }
      else if (rule.effect === "screen") screen.push(rule.id);
      else alerts.push(rule.id);
    });

    var suggestion;
    if (zones.red) suggestion = "red";
    else if (zones.yellow) suggestion = "yellow";
    else if (missing.length === 0 && input.invalid.length === 0 && zones.green) suggestion = "green";
    else suggestion = "incomplete";

    return {
      ruleSet: def.ruleSet,
      versionNo: def.versionNo,
      suggestion: suggestion,
      firedRules: fired,
      screenItems: screen,
      alerts: alerts,
      missingInputs: missing,
      invalidInputs: input.invalid
    };
  }

  function lint(definitionJson) { return JSON.stringify(lintDefinition(JSON.parse(definitionJson))); }

  root.triageRules = { evaluate: evaluate, evaluateAll: evaluateAll, lint: lint };
})(typeof globalThis !== "undefined" ? globalThis : this);
